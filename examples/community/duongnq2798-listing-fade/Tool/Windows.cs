using System.Globalization;

namespace ListingFade.Tool;

/// <summary>
/// One row of <c>checksums.csv</c>: the monthly archive files that cover <paramref name="Days"/> days from a listing,
/// and the SHA-256 of their bytes joined in that order (candles by month, then funding by month).
/// </summary>
/// <param name="Symbol">The listing the window belongs to.</param>
/// <param name="Contract">The contract whose files are read: the listing itself, or the older coin that stands in for it.</param>
public sealed record Window(string Period, string Series, int Days, string Symbol, string Contract, IReadOnlyList<string> CandleMonths, IReadOnlyList<string> FundingMonths, string Sha256)
{
    public const string HedgeSeries = "hedge";

    public IEnumerable<string> CandleFiles => CandleMonths.Select(m => $"klines/{Contract}/1h/{Contract}-1h-{m}.zip");

    public IEnumerable<string> FundingFiles => FundingMonths.Select(m => $"fundingRate/{Contract}/{Contract}-fundingRate-{m}.zip");

    public IEnumerable<string> Files => CandleFiles.Concat(FundingFiles);

    /// <summary>Name in the catalog. A stand-in carries the listing in front, so one coin can stand in twice.</summary>
    public string InstrumentSymbol => Symbol == Contract ? $"{Contract}-PERP" : $"{Symbol}.{Contract}-PERP";

    public static IReadOnlyList<Window> Load(string path) =>
        File.ReadLines(path).Skip(1).Select(line => line.Split(',')).Select(f => new Window(
            f[0], f[1], int.Parse(f[2], CultureInfo.InvariantCulture), f[3], f[4], Months(f[5]), Months(f[6]), f[7])).ToList();

    private static string[] Months(string field) => field.Split(' ', StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>One traded row of <c>universe.csv</c>, in listing order.</summary>
public sealed record UniverseRow(DateTimeOffset FirstDay, string Symbol, string Period)
{
    public static IReadOnlyList<UniverseRow> LoadIncluded(string path) =>
        File.ReadLines(path).Skip(1).Select(line => line.Split(',')).Where(f => f[3] == "included").Select(f => new UniverseRow(
            DateTimeOffset.ParseExact(f[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal), f[1], f[2])).ToList();
}
