using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ListingFade.Tool;

/// <summary>A file of the archive: the day or month in its name, and when the archive last wrote it.</summary>
public readonly record struct ArchiveFile(string Date, DateTimeOffset Written);

/// <summary>What the archive holds of one contract. Only names and dates are read here, never a price.</summary>
/// <param name="Days">Daily files, at least up to the first one that existed at the freeze.</param>
public sealed record ArchivedContract(string Symbol, IReadOnlyList<ArchiveFile> Days, IReadOnlyList<ArchiveFile> CandleMonths, IReadOnlyList<ArchiveFile> FundingMonths);

/// <summary>One row of <c>exclusions.csv</c>: a contract that is not a new listing, and whether it may still replace one.</summary>
public sealed record Exclusion(string Symbol, bool MayStandIn, string Reason)
{
    public static IReadOnlyDictionary<string, Exclusion> Load(string path) => File.ReadLines(path).Skip(1).Select(line => line.Split(',')).ToDictionary(
        f => f[0], f => new Exclusion(f[0], f[1] switch { "yes" => true, "no" => false, _ => throw new FormatException($"{f[0]}: may_stand_in is yes or no.") }, f[2]), StringComparer.Ordinal);
}

/// <summary>One page of an archive directory listing.</summary>
public sealed record ArchivePage(IReadOnlyList<(string Key, DateTimeOffset Written)> Files, IReadOnlyList<string> Directories, string? Next);

/// <summary>Rebuilds <c>universe.csv</c> from the archive's file list and <c>exclusions.csv</c> and compares it with the shipped file.</summary>
public static class Universe
{
    /// <summary>When the rules and <c>universe.csv</c> were frozen, before any holdout price was read.</summary>
    public static readonly DateTimeOffset Freeze = new(2026, 12, 22, 9, 29, 0, TimeSpan.Zero);

    private const string ListUrl = "https://s3-ap-northeast-1.amazonaws.com/data.binance.vision";
    private const string Root = "data/futures/um/";
    private const string Header = "first_day,symbol,period,status,reason,established_1,established_2,established_3";
    private const int PerMonth = 10;
    private const int MinimumAgeDays = 365;
    private const int Connections = 6;
    private const int RowsShown = 20;

    private static readonly (string Name, string From, string To)[] Periods = [("development", "2022-01-01", "2024-08-31"), ("holdout", "2024-09-01", "2026-01-31")];

    public static async Task<int> RunAsync()
    {
        IReadOnlyDictionary<string, Exclusion> exclusions = Exclusion.Load($"{Program.EntryRoot}/exclusions.csv");
        long started = Environment.TickCount64;
        IReadOnlyList<ArchivedContract> archive = await ListAsync();
        Console.WriteLine($"listed         {archive.Count} USDT contracts in {(Environment.TickCount64 - started) / 1000} s");
        return Compare(await File.ReadAllBytesAsync($"{Program.EntryRoot}/universe.csv"), archive, exclusions, $"{Program.DataRoot}/universe.csv");
    }

    /// <summary>
    /// Returns 0 when the archive gives the shipped bytes. Files of later months cannot change a row. A file dated inside
    /// the two periods can, so if the first attempt differs, files written after the freeze are left out and a note says so.
    /// </summary>
    public static int Compare(byte[] shipped, IReadOnlyList<ArchivedContract> archive, IReadOnlyDictionary<string, Exclusion> exclusions, string rebuiltPath)
    {
        string rebuilt = Build(archive, exclusions, DateTimeOffset.MaxValue);
        bool same = Same(rebuilt);
        if (!same && Same(Build(archive, exclusions, Freeze)))
        {
            same = true;
            Console.WriteLine($"note  the archive wrote files of the two periods after the freeze of {Freeze:yyyy-MM-dd HH:mm} UTC; they are left out");
        }

        string[] before = Rows(Encoding.UTF8.GetString(shipped));
        string[] after = Rows(rebuilt);
        if (!same)
        {
            Show("-", "rows only in the shipped file", before.Except(after, StringComparer.Ordinal).ToList());
            Show("+", "rows only in the rebuilt file", after.Except(before, StringComparer.Ordinal).ToList());
            Directory.CreateDirectory(Path.GetDirectoryName(rebuiltPath)!);
            File.WriteAllText(rebuiltPath, rebuilt);
            Console.WriteLine($"rebuilt file   {rebuiltPath}");
        }

        Console.WriteLine($"{(same ? "PASS" : "FAIL")}  universe.csv is what the archive's file list and exclusions.csv produce, {before.Length - 1} rows");
        return same ? 0 : 1;

        bool Same(string text) => Encoding.UTF8.GetBytes(text).AsSpan().SequenceEqual(shipped);

        static string[] Rows(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        static void Show(string sign, string title, List<string> rows)
        {
            Console.WriteLine($"{title}: {rows.Count}{(rows.Count > RowsShown ? $", the first {RowsShown} are" : string.Empty)}");
            rows.Take(RowsShown).ToList().ForEach(row => Console.WriteLine($"{sign} {row}"));
        }
    }

    /// <summary>The text of <c>universe.csv</c>, from the files the archive had written by <paramref name="asOf"/>.</summary>
    public static string Build(IEnumerable<ArchivedContract> archive, IReadOnlyDictionary<string, Exclusion> exclusions, DateTimeOffset asOf)
    {
        List<Contract> contracts = [];
        foreach (ArchivedContract contract in archive)
        {
            if (Dates(contract.Days).Min(StringComparer.Ordinal) is { } first)
            {
                contracts.Add(new Contract(contract.Symbol, first, Dates(contract.CandleMonths).ToHashSet(StringComparer.Ordinal), Dates(contract.FundingMonths).ToHashSet(StringComparer.Ordinal)));
            }
        }

        contracts.Sort((a, b) => string.CompareOrdinal(a.FirstDay, b.FirstDay) is var byDay && byDay != 0 ? byDay : string.CompareOrdinal(a.Symbol, b.Symbol));
        List<Contract> candidates = contracts.Where(c => !exclusions.TryGetValue(c.Symbol, out Exclusion? e) || e.MayStandIn).OrderBy(c => c.Symbol, StringComparer.Ordinal).ToList();
        Dictionary<string, int> eligible = new(StringComparer.Ordinal);
        StringBuilder text = new StringBuilder(Header).Append('\n');
        foreach (Contract contract in contracts)
        {
            string? period = Periods.FirstOrDefault(p => string.CompareOrdinal(p.From, contract.FirstDay) <= 0 && string.CompareOrdinal(contract.FirstDay, p.To) <= 0).Name;
            if (period is null)
            {
                continue;
            }

            (string status, string reason) = ("included", string.Empty);
            string month = contract.FirstDay[..7];
            if (exclusions.TryGetValue(contract.Symbol, out Exclusion? exclusion))
            {
                (status, reason) = ("excluded", exclusion.Reason);
            }
            else if ((eligible[month] = eligible.GetValueOrDefault(month) + 1) > PerMonth)
            {
                (status, reason) = ("over-cap", "after the first ten of its month");
            }

            string[] standIns = status == "included" ? StandIns(contract, candidates) : ["", "", ""];
            text.AppendJoin(',', [contract.FirstDay, contract.Symbol, period, status, reason, .. standIns]).Append('\n');
        }

        return text.ToString();

        IEnumerable<string> Dates(IEnumerable<ArchiveFile> files) => files.Where(f => f.Written <= asOf).Select(f => f.Date);
    }

    /// <summary>
    /// Three contracts at least a year old with files for the month of the entry, picked by a hash of the listing's name.
    /// None are named when nothing qualifies, which an incomplete file list would cause and the comparison then reports.
    /// </summary>
    private static string[] StandIns(Contract listing, List<Contract> candidates)
    {
        DateOnly listed = DateOnly.ParseExact(listing.FirstDay, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        string latest = Day(listed.AddDays(-MinimumAgeDays));
        string entryMonth = Day(listed.AddDays(4))[..7];
        List<string> old = candidates.Where(c => string.CompareOrdinal(c.FirstDay, latest) <= 0 && c.CandleMonths.Contains(entryMonth) && c.FundingMonths.Contains(entryMonth)).Select(c => c.Symbol).ToList();
        return old.Count == 0 ? ["", "", ""] : [Pick(string.Empty), Pick("#1"), Pick("#2")];

        string Pick(string suffix) => old[(int)(new BigInteger(SHA256.HashData(Encoding.UTF8.GetBytes(listing.Symbol + suffix)), isUnsigned: true, isBigEndian: true) % old.Count)];
    }

    /// <summary>Reads one page of the archive's S3 listing.</summary>
    public static ArchivePage ParsePage(string xml)
    {
        XElement root;
        try
        {
            root = XDocument.Parse(xml).Root!;
        }
        catch (XmlException e)
        {
            throw new InvalidDataException($"The archive did not answer with a file list: {e.Message}", e);
        }

        XNamespace ns = root.Name.Namespace;
        if (root.Name.LocalName != "ListBucketResult")
        {
            throw new InvalidDataException($"The archive did not answer with a file list but with '{root.Name.LocalName}'.");
        }

        List<(string Key, DateTimeOffset Written)> files = root.Elements(ns + "Contents").Select(c => (
            c.Element(ns + "Key")!.Value, DateTimeOffset.Parse(c.Element(ns + "LastModified")!.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal))).ToList();
        List<string> directories = root.Elements(ns + "CommonPrefixes").Select(p => p.Element(ns + "Prefix")!.Value).ToList();
        string? next = root.Element(ns + "IsTruncated")?.Value == "true" ? root.Element(ns + "NextMarker")?.Value ?? files[^1].Key : null;
        return new ArchivePage(files, directories, next);
    }

    /// <summary>The dates in the names of a contract's zip files. The archive keeps a checksum file next to each.</summary>
    public static IReadOnlyList<ArchiveFile> Dated(ArchivePage page, string stem) => page.Files
        .Select(f => (Name: f.Key[(f.Key.LastIndexOf('/') + 1)..], f.Written))
        .Where(f => f.Name.StartsWith(stem, StringComparison.Ordinal) && f.Name.EndsWith(".zip", StringComparison.Ordinal))
        .Select(f => new ArchiveFile(f.Name[stem.Length..^".zip".Length], f.Written)).ToList();

    /// <summary>Lists every USDT contract. The four-hour files are used because the shipped file was first made from them.</summary>
    private static async Task<IReadOnlyList<ArchivedContract>> ListAsync()
    {
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };
        string candles = $"{Root}monthly/klines/";
        List<string> symbols = [];
        string? marker = null;
        do
        {
            ArchivePage page = await PageAsync($"prefix={candles}&delimiter=/{(marker is null ? string.Empty : $"&marker={Uri.EscapeDataString(marker)}")}", CancellationToken.None);
            symbols.AddRange(page.Directories.Select(d => d[candles.Length..^1]).Where(s => s.EndsWith("USDT", StringComparison.Ordinal)));
            marker = page.Next;
        }
        while (marker is not null);

        // Only a contract that is a year old by the last listing can stand in for one, so only those need their months.
        string oldEnough = Day(DateOnly.ParseExact(Periods[^1].To, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-MinimumAgeDays));
        ArchivedContract[] contracts = new ArchivedContract[symbols.Count];
        int done = 0;
        await Parallel.ForEachAsync(Enumerable.Range(0, symbols.Count), new ParallelOptions { MaxDegreeOfParallelism = Connections }, async (i, ct) =>
        {
            string symbol = symbols[i];
            string name = Uri.EscapeDataString(symbol);
            string days = $"prefix={Root}daily/klines/{name}/4h/";
            IReadOnlyList<ArchiveFile> first = Dated(await PageAsync($"{days}&max-keys=2", ct), $"{symbol}-4h-");
            if (first.Any(f => f.Written > Freeze && string.CompareOrdinal(f.Date, Periods[^1].To) <= 0))
            {
                first = Dated(await PageAsync(days, ct), $"{symbol}-4h-");
            }

            bool needsMonths = first.Any(f => string.CompareOrdinal(f.Date, oldEnough) <= 0);
            contracts[i] = new ArchivedContract(symbol, first,
                needsMonths ? Dated(await PageAsync($"prefix={candles}{name}/4h/", ct), $"{symbol}-4h-") : [],
                needsMonths ? Dated(await PageAsync($"prefix={Root}monthly/fundingRate/{name}/", ct), $"{symbol}-fundingRate-") : []);
            if (Interlocked.Increment(ref done) is int n && n % 200 == 0)
            {
                Console.WriteLine($"  {n} of {symbols.Count} contracts");
            }
        });
        return contracts;

        async Task<ArchivePage> PageAsync(string query, CancellationToken ct) =>
            ParsePage(Encoding.UTF8.GetString(await Archive.DownloadAsync(http, $"{ListUrl}?{query}", ct)));
    }

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed record Contract(string Symbol, string FirstDay, HashSet<string> CandleMonths, HashSet<string> FundingMonths);
}
