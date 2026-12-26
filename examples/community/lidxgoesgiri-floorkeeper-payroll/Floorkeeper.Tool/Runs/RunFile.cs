using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Floorkeeper.Tool.Data;

namespace Floorkeeper.Tool.Runs;

/// <summary>
/// The config of a backtest. It already says which prices the run reads, for which period and from which archive, so the
/// same file that drives the Engine drives the download.
/// </summary>
internal sealed class RunFile
{
    private readonly string _json;

    private RunFile(string path, string json)
    {
        _json = json;
        Config = JsonSerializer.Deserialize<BacktestRunConfig>(json, BytexJson.Strict)
            ?? throw new JsonException("The file is empty.");
        FilePath = path;
        Feeds = [.. Config.Data.Select(ToFeed)];
        Symbol = Only(Feeds.Select(feed => feed.Symbol), "coin");
        Archive = Only(Config.Data.Select(data => data.CatalogPath), "catalogPath");
        Start = Config.Start ?? throw new UsageException($"{path} needs a start.");
        End = Config.End ?? throw new UsageException($"{path} needs an end.");
        EntryFolder = FindEntryFolder(path);
    }

    public string FilePath { get; }

    /// <summary>The run as the Engine reads it.</summary>
    public BacktestRunConfig Config { get; }

    /// <summary>In the order of the config, which is also the order the Engine handles bars of the same hour in.</summary>
    public IReadOnlyList<Feed> Feeds { get; }

    public string Symbol { get; }

    public string Archive { get; }

    /// <summary>When the first bar closes.</summary>
    public UnixNanos Start { get; }

    /// <summary>When the last bar closes.</summary>
    public UnixNanos End { get; }

    /// <summary>Whether the account holds coin and money, without margin.</summary>
    public bool IsCash => Config.Venues is [{ AccountType: AccountType.Cash }];

    /// <summary>The money the account starts with.</summary>
    public decimal StartingBalance => Money.Parse(Config.Venues[0].StartingBalances[0]).Amount;

    /// <summary>The folder with <c>instruments.csv</c>: the one the config is in, or one above it.</summary>
    public string EntryFolder { get; }

    /// <summary>The coins and the terms they trade under, unless a command names another sheet.</summary>
    public string InstrumentFile => $"{EntryFolder}/{InstrumentSheet.FileName}";

    /// <summary>The first day of every month the bars open in. A bar opens an hour before it closes.</summary>
    public IEnumerable<DateOnly> Months
    {
        get
        {
            DateOnly last = MonthOf(End);
            for (DateOnly month = MonthOf(Start); month <= last; month = month.AddMonths(1))
            {
                yield return month;
            }
        }
    }

    public static RunFile Read(string path)
    {
        try
        {
            return new RunFile(path, File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            throw new UsageException($"Cannot read the config {path}: {error.Message}");
        }
    }

    /// <summary>The same run with another coin, over whole months, reading another archive.</summary>
    public RunFile ForMonths(string symbol, DateOnly first, int months, string archive)
    {
        JsonNode run = JsonNode.Parse(_json.Replace($"BINANCE/{Symbol}", $"BINANCE/{symbol}", StringComparison.Ordinal))!;
        DateOnly next = first.AddMonths(months);
        run["start"] = first.ToString("yyyy-MM-dd'T01:00:00Z'", CultureInfo.InvariantCulture);
        run["end"] = next.ToString("yyyy-MM-dd'T00:00:00Z'", CultureInfo.InvariantCulture);
        foreach (JsonNode? data in run["data"]!.AsArray())
        {
            data!["catalogPath"] = archive;
            if (data["dataKind"]!.GetValue<string>() == "funding")
            {
                // Funding at the very end is in the file of the next month. An archive of these months alone has no such file, and a
                // run has to come out the same whichever archive it reads.
                data["end"] = next.AddDays(-1).ToString("yyyy-MM-dd'T23:59:59Z'", CultureInfo.InvariantCulture);
            }
        }

        return new RunFile(FilePath, run.ToJsonString());
    }

    /// <summary>
    /// The same run with one setting of its strategy, its monthly charge or its venue changed, such as <c>strategy.worstDrop=0.40</c>.
    /// Only a setting the config already has can be changed, so a slip of the pen is not taken for a result.
    /// </summary>
    public RunFile With(string change)
    {
        string[] sides = change.Split('=', 2);
        string[] name = sides[0].Split('.', 2);
        JsonNode run = JsonNode.Parse(_json)!;
        JsonNode? settings = name[0] switch
        {
            "strategy" => run["strategies"]![0]!["payload"],
            "charge" => run["venues"]![0]!["modules"]![0]!["parameters"],
            "venue" => run["venues"]![0],
            _ => null,
        };
        if (sides.Length < 2 || name.Length < 2 || settings?[name[1]] is not { } old)
        {
            throw new UsageException($"--set {change}: use strategy.<name>=<value>, charge.<name>=<value> or venue.<name>=<value>, with a name that is in the config.");
        }

        try
        {
            settings[name[1]] = old.GetValueKind() == JsonValueKind.String ? sides[1] : JsonNode.Parse(sides[1]);
            return new RunFile(FilePath, run.ToJsonString());
        }
        catch (JsonException error)
        {
            throw new UsageException($"--set {change}: {error.Message}");
        }
    }

    private static Feed ToFeed(BacktestDataConfig data)
    {
        Feed? feed = data switch
        {
            { DataKind: "bars", CandleSeries: { } series } => new Feed(series.MarketKey, series),
            { DataKind: "funding", MarketKey: { } market } => new Feed(market, null),
            _ => null,
        };
        bool isPublished = feed is not null
            && feed.Market.Venue.Value == "BINANCE"
            && (feed.Bars is null || feed.Bars == CandleSeries.Parse($"bx-candle:v2/BINANCE/{feed.Market.Symbol}/hour/1/last/provider"));
        return isPublished ? feed! : throw new UsageException("Only hourly bars and funding rates of BINANCE can be downloaded.");
    }

    private static string Only(IEnumerable<string> values, string name)
    {
        string[] different = [.. values.Distinct()];
        return different.Length == 1 ? different[0] : throw new UsageException($"All data of a run must have the same {name}.");
    }

    private static DateOnly MonthOf(UnixNanos barClose)
    {
        DateTime opens = barClose.ToDateTimeUtc().AddHours(-1);
        return new DateOnly(opens.Year, opens.Month, 1);
    }

    private static string FindEntryFolder(string path)
    {
        for (DirectoryInfo? folder = Directory.GetParent(Path.GetFullPath(path)); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, InstrumentSheet.FileName)))
            {
                return folder.FullName;
            }
        }

        throw new UsageException($"There is no {InstrumentSheet.FileName} next to {path} or in a folder above it.");
    }
}
