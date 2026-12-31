using System.IO.Compression;

namespace ExitPilot.Tools;

/// <summary>One candle of Binance. <paramref name="Start"/> is the Unix second at which it opened.</summary>
internal readonly record struct Candle(long Start, decimal Open, decimal High, decimal Low, decimal Close, decimal Volume);

/// <summary>Reads Binance's zipped price and funding files.</summary>
internal static class Prices
{
    private const long MicrosecondsFrom = 100_000_000_000_000L;

    public static IEnumerable<Candle> Candles(string zip) =>
        Rows(zip).Select(c => new Candle(Seconds(c[0]), Lists.Number(c[1]), Lists.Number(c[2]), Lists.Number(c[3]), Lists.Number(c[4]), Lists.Number(c[5])));

    /// <summary>Settlement time in milliseconds and the rate.</summary>
    public static IEnumerable<(long Milliseconds, decimal Rate)> Funding(string zip) =>
        Rows(zip).Select(c => (Lists.Long(c[0]), Lists.Number(c[2])));

    // Binance writes milliseconds, and microseconds in its spot files since 2025.
    private static long Seconds(string text)
    {
        long value = Lists.Long(text);
        return value >= MicrosecondsFrom ? value / 1_000_000L : value / 1_000L;
    }

    private static IEnumerable<string[]> Rows(string zip)
    {
        using ZipArchive archive = ZipFile.OpenRead(zip);
        ZipArchiveEntry entry = archive.Entries.Single();
        using StreamReader reader = new(entry.Open());
        while (reader.ReadLine() is { } line)
        {
            // Some files start with a header, others with the first row.
            if (line.Length > 0 && char.IsAsciiDigit(line[0]))
            {
                yield return line.Split(',');
            }
        }
    }
}
