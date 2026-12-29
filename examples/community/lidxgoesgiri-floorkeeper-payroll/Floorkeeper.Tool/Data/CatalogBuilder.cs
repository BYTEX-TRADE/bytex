using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using Floorkeeper.Tool.Runs;

namespace Floorkeeper.Tool.Data;

/// <summary>
/// Builds the archive a run reads. The new archive takes the place of the old one only when every file matched its
/// checksum and the prices cover the whole run, so an archive that exists is a complete one.
/// </summary>
internal sealed class CatalogBuilder
{
    /// <summary>Marks a folder as made by this tool. A folder without it is never deleted.</summary>
    private const string _markerFile = "floorkeeper.json";

    private const int _hoursOfFall = 4;
    private const int _hoursOfFunding = 8;

    private readonly BinanceArchive _binance;
    private readonly IReadOnlyList<InstrumentRow> _instruments;
    private readonly Manifest _manifest;
    private readonly TextWriter _output;

    public CatalogBuilder(BinanceArchive binance, IReadOnlyList<InstrumentRow> instruments, Manifest manifest, TextWriter output)
    {
        _binance = binance;
        _instruments = instruments;
        _manifest = manifest;
        _output = output;
    }

    public async Task BuildAsync(RunFile run, bool record)
    {
        RequireOurs(run.Archive);
        if (record)
        {
            await RecordAsync(run);
        }

        (Feed Feed, string[] Paths)[] needed = [.. run.Feeds.Select(feed => (feed, FilesOf(feed, run).ToArray()))];
        string[] unknown = [.. needed.SelectMany(part => part.Paths).Where(path => _manifest.Sha256(path) is null)];
        if (unknown.Length > 0)
        {
            throw new CheckFailedException(
                $"{unknown.Length} files have no checksum in {_manifest.FilePath}, the first is {unknown[0]}. Add --record to take the checksums Binance publishes.");
        }

        List<IData> data = [];
        foreach ((Feed feed, string[] paths) in needed)
        {
            ArchiveFile[] files = await _binance.FetchAsync([.. paths.Select(path => (path, _manifest.Sha256(path)!))]);
            data.AddRange(feed.Bars is { } series ? await ReadBarsAsync(files, feed, series, run) : await ReadFundingAsync(files, feed, run));
        }

        await ReplaceArchiveAsync(run, needed.SelectMany(part => part.Paths).Distinct().Count(), data);
    }

    /// <summary>
    /// A file per month, and one for every day the manifest names because the month lacks it. A contract without prices of its own has
    /// the files of the coin, and none for its funding.
    /// </summary>
    private IEnumerable<string> FilesOf(Feed feed, RunFile run)
    {
        if (TermsOf(feed).Funding is not null)
        {
            return feed.Bars is null ? [] : FilesOf(run.Feeds.First(other => !other.IsPerp), run);
        }

        return run.Months.Select(feed.MonthlyFile).Concat(run.Months.SelectMany(DaysOf).Select(feed.DailyFile).Where(path => _manifest.Sha256(path) is not null));
    }

    /// <summary>
    /// Takes the checksums Binance publishes for the files of a run into the manifest. Where a monthly file has no bar at
    /// all on some day, the file of that day is added if there is one.
    /// </summary>
    private async Task RecordAsync(RunFile run)
    {
        foreach (Feed feed in run.Feeds.Where(feed => TermsOf(feed).Funding is null))
        {
            ArchiveFile[] months = await RecordAsync([.. run.Months.Select(feed.MonthlyFile)], areRequired: true);
            if (feed.Bars is { } series)
            {
                HashSet<DateOnly> days = [.. months.SelectMany(file => BinanceArchive.ReadBars(file, series, TermsOf(feed))).Select(OpenDay)];
                await RecordAsync([.. run.Months.SelectMany(DaysOf).Where(day => !days.Contains(day)).Select(feed.DailyFile)], areRequired: false);
            }
        }

        _manifest.Save();
    }

    private async Task<ArchiveFile[]> RecordAsync(string[] paths, bool areRequired)
    {
        string?[] checksums = await _binance.PublishedChecksumsAsync(paths);
        int missing = Array.IndexOf(checksums, null);
        if (areRequired && missing >= 0)
        {
            throw new CheckFailedException($"{paths[missing]} is not published.");
        }

        (string Path, string Sha256)[] published = [.. paths.Zip(checksums).Where(file => file.Second is not null).Select(file => (file.First, file.Second!))];
        ArchiveFile[] files = await _binance.FetchAsync(published);
        foreach ((ArchiveFile file, (_, string sha256)) in files.Zip(published))
        {
            _manifest.Set(file.Path, sha256, BinanceArchive.CountRows(file));
        }

        return files;
    }

    private InstrumentRow TermsOf(Feed feed) =>
        _instruments.FirstOrDefault(row => row.Symbol == feed.Symbol && row.IsPerp == feed.IsPerp)
        ?? throw new UsageException($"The sheet of coins has no line for {feed.Market}.");

    private async Task<IEnumerable<IData>> ReadBarsAsync(ArchiveFile[] files, Feed feed, CandleSeries series, RunFile run)
    {
        List<Bar> bars = [];
        foreach (Bar bar in files.SelectMany(file => BinanceArchive.ReadBars(file, series, TermsOf(feed))).OrderBy(bar => bar.EventTime))
        {
            bool isRepeated = bars.Count > 0 && bars[^1].EventTime == bar.EventTime;
            if (isRepeated && bars[^1] != bar)
            {
                throw new CheckFailedException($"{series}: two files disagree about the hour that closes at {Text(bar.EventTime)}.");
            }

            if (!isRepeated)
            {
                bars.Add(bar);
            }
        }

        // The Engine starts a run at the first price it finds and says nothing when that is late. A coin that has left the venue stops
        // at some hour of its last month.
        foreach (UnixNanos edge in TermsOf(feed).To == run.Months.Last() ? (UnixNanos[])[run.Start] : [run.Start, run.End])
        {
            if (!bars.Exists(bar => bar.EventTime == edge))
            {
                throw new CheckFailedException($"{series} has no bar that closes at {Text(edge)}, where the run starts or ends.");
            }
        }

        List<UnixNanos> missing = MissingHours(bars);
        string gaps = missing.Count == 0 ? "no hour missing" : $"{missing.Count} {(missing.Count == 1 ? "hour" : "hours")} missing: {string.Join(", ", missing.Select(Text))}";
        string fall = (DeepestFall(bars) * 100m).ToString("0.0", CultureInfo.InvariantCulture);
        await _output.WriteLineAsync($"{series}: {bars.Count} bars, {Text(bars[0].EventTime)} to {Text(bars[^1].EventTime)}, deepest fall in {_hoursOfFall} hours {fall}%, {gaps}");
        return bars.Cast<IData>();
    }

    private async Task<IEnumerable<IData>> ReadFundingAsync(ArchiveFile[] files, Feed feed, RunFile run)
    {
        List<FundingRateUpdate> rates = [.. files.SelectMany(file => BinanceArchive.ReadFunding(file, feed.Market))];
        if (TermsOf(feed).Funding is { } rate)
        {
            const long pause = _hoursOfFunding * UnixNanos.NanosPerHour;
            // The first price closes at 01:00, an hour after the first payment.
            for (UnixNanos time = run.Start.AddNanos(-UnixNanos.NanosPerHour); time <= run.End; time = time.AddNanos(pause))
            {
                rates.Add(new FundingRateUpdate(feed.Market, rate, time.AddNanos(pause), time, time));
            }
        }

        await _output.WriteLineAsync($"{feed.Market}: {rates.Count} funding rates, {Text(rates[0].EventTime)} to {Text(rates[^1].EventTime)}");
        return rates.Cast<IData>();
    }

    private static List<UnixNanos> MissingHours(List<Bar> bars)
    {
        List<UnixNanos> missing = [];
        for (int i = 1; i < bars.Count; i++)
        {
            for (UnixNanos hour = bars[i - 1].EventTime.AddNanos(UnixNanos.NanosPerHour); hour.CompareTo(bars[i].EventTime) < 0; hour = hour.AddNanos(UnixNanos.NanosPerHour))
            {
                missing.Add(hour);
            }
        }

        return missing;
    }

    /// <summary>From a close to the lowest price of the next hours: what a hedge that is checked that often has to survive.</summary>
    private static decimal DeepestFall(List<Bar> bars)
    {
        decimal deepest = 0m;
        for (int i = 0; i < bars.Count; i++)
        {
            UnixNanos last = bars[i].EventTime.AddNanos(_hoursOfFall * UnixNanos.NanosPerHour);
            for (int j = i + 1; j < bars.Count && bars[j].EventTime.CompareTo(last) <= 0; j++)
            {
                deepest = Math.Max(deepest, 1m - (bars[j].Low.Value / bars[i].Close.Value));
            }
        }

        return deepest;
    }

    private async Task ReplaceArchiveAsync(RunFile run, int files, List<IData> data)
    {
        string building = $"{run.Archive}.tmp";
        await DeleteOursAsync(building);
        Directory.CreateDirectory(building);
        // Open until the archive is complete, which tells another run of this command that the folder is in use.
        await using (FileStream marker = new($"{building}/{_markerFile}", FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(marker, new { config = run.FilePath, files, createdBy = "floorkeeper data" });
            MarketArchive archive = new(building);
            await archive.WriteInstrumentsAsync(run.Feeds.Select(TermsOf).Distinct().Select(row => row.ToInstrument()));
            // The Engine skips files outside the period of a run, so a year per file keeps it from reading six to use one.
            foreach (IGrouping<int, IData> year in data.GroupBy(item => item.CreatedTime.ToDateTimeUtc().Year))
            {
                await archive.WriteAsync(year);
            }
        }

        await DeleteOursAsync(run.Archive);
        await WhenReleasedAsync(() => Directory.Move(building, run.Archive));
        await _output.WriteLineAsync($"{run.Archive}: complete, from {files} files");
    }

    private static void RequireOurs(string folder)
    {
        if (Directory.Exists(folder) && !File.Exists($"{folder}/{_markerFile}"))
        {
            throw new UsageException($"{folder} was not made by this command, so it is left alone. Move it, or change the catalogPath of the run.");
        }
    }

    private static async Task DeleteOursAsync(string folder)
    {
        RequireOurs(folder);
        if (!Directory.Exists(folder))
        {
            return;
        }

        try
        {
            await using FileStream marker = new($"{folder}/{_markerFile}", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            throw new UsageException($"{folder} is in use by another run of this command.");
        }

        // Moved first, because Windows moves all of a folder or nothing: a file somebody has open stops this before any other is gone.
        string old = $"{folder}.{Guid.NewGuid():N}";
        await WhenReleasedAsync(() => Directory.Move(folder, old));
        await WhenReleasedAsync(() => Directory.Delete(old, recursive: true));
    }

    /// <summary>Windows does not move or delete a folder while a virus scanner still reads a file in it.</summary>
    private static async Task WhenReleasedAsync(Action change)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                change();
                return;
            }
            catch (Exception error) when (attempt < 20 && error is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(100);
            }
        }
    }

    private static IEnumerable<DateOnly> DaysOf(DateOnly month) =>
        Enumerable.Range(0, DateTime.DaysInMonth(month.Year, month.Month)).Select(month.AddDays);

    private static DateOnly OpenDay(Bar bar) => DateOnly.FromDateTime(bar.EventTime.ToDateTimeUtc().AddHours(-1));

    private static string Text(UnixNanos time) => time.ToDateTimeUtc().ToString("yyyy-MM-dd'T'HH:mm'Z'", CultureInfo.InvariantCulture);
}
