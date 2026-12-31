using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace HomemadeCalls;

/// <summary>
/// <c>fetch &lt;directory&gt;</c> downloads the Binance archives listed in archives.sha256, refuses any whose checksum
/// differs, and writes their candles into <c>&lt;directory&gt;/catalog</c>.
/// </summary>
internal static class Program
{
    private const string Source = "https://data.binance.vision/data/spot/monthly/klines";

    /// <summary>Archives from 2025 on are stamped in microseconds, earlier ones in milliseconds.</summary>
    private const long SmallestMicroseconds = 100_000_000_000_000;

    private static async Task<int> Main(string[] args)
    {
        if (args is not ["fetch", string directory])
        {
            await Console.Error.WriteLineAsync("Usage: fetch <directory>");
            return 1;
        }

        string catalogPath = Path.Combine(directory, "catalog");
        if (Directory.Exists(catalogPath))
        {
            await Console.Error.WriteLineAsync($"{catalogPath} exists. Delete it to build it again.");
            return 1;
        }

        (string Hash, string Name)[] archives = Pinned();
        string downloads = Directory.CreateDirectory(Path.Combine(directory, "archives")).FullName;
        using (HttpClient http = new())
        {
            await Parallel.ForEachAsync(archives, new ParallelOptions { MaxDegreeOfParallelism = 8 },
                async (archive, stop) => await DownloadAsync(http, archive, downloads, stop));
        }

        Console.WriteLine($"{archives.Length} archives match archives.sha256");
        MarketArchive catalog = new(catalogPath);
        foreach (Instrument instrument in new[] { Pair(Currencies.BTC, 5), Pair(Currencies.ETH, 4) })
        {
            string prefix = $"{instrument.Id.Symbol}-";
            List<Bar> candles = [.. archives.Where(a => a.Name.StartsWith(prefix, StringComparison.Ordinal))
                .Select(a => a.Name).Order(StringComparer.Ordinal).SelectMany(name => Candles(instrument, Path.Combine(downloads, name)))];
            await catalog.WriteInstrumentsAsync([instrument]);
            await catalog.WriteBarsAsync(candles);
            Console.WriteLine($"{instrument.Id.Symbol}: {candles.Count} hourly candles closing {candles[0].EventTime} to {candles[^1].EventTime}");
        }

        return 0;
    }

    private static (string Hash, string Name)[] Pinned()
    {
        using StreamReader reader = new(typeof(Program).Assembly.GetManifestResourceStream("archives.sha256")!);
        return [.. reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split("  ")).Select(parts => (parts[0], parts[1]))];
    }

    private static async Task DownloadAsync(HttpClient http, (string Hash, string Name) archive, string directory, CancellationToken stop)
    {
        string path = Path.Combine(directory, archive.Name);
        if (File.Exists(path) && Hash(await File.ReadAllBytesAsync(path, stop)) == archive.Hash)
        {
            return;
        }

        string symbol = archive.Name[..archive.Name.IndexOf('-', StringComparison.Ordinal)];
        byte[] content = await http.GetByteArrayAsync($"{Source}/{symbol}/1h/{archive.Name}", stop);
        if (Hash(content) != archive.Hash)
        {
            throw new InvalidDataException($"{archive.Name} has SHA-256 {Hash(content)}, not the {archive.Hash} these results were made from.");
        }

        await File.WriteAllBytesAsync(path, content, stop);
    }

    private static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <summary>A Binance spot pair with the venue's price step, lot, smallest order and standard fee.</summary>
    private static CurrencyPair Pair(Currency coin, byte lotDecimals) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol($"{coin.Code}USDT"), new Venue("BINANCE")),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        BaseCurrency = coin,
        QuoteCurrency = Currencies.USDT,
        PricePrecision = 2,
        PriceIncrement = new Price(0.01m, 2),
        SizePrecision = lotDecimals,
        SizeIncrement = new Quantity(new decimal(1, 0, 0, false, lotDecimals), lotDecimals),
        MinNotional = new Money(5m, Currencies.USDT),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    private static IEnumerable<Bar> Candles(Instrument instrument, string path)
    {
        CandleSeries hourly = new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
        using ZipArchive zip = ZipFile.OpenRead(path);
        using StreamReader reader = new(zip.Entries.Single().Open());
        while (reader.ReadLine() is { } line)
        {
            // open time, open, high, low, close, volume, ...
            string[] fields = line.Split(',');
            long opened = long.Parse(fields[0], CultureInfo.InvariantCulture);
            UnixNanos closes = (opened >= SmallestMicroseconds ? UnixNanos.FromMicroseconds(opened) : UnixNanos.FromMilliseconds(opened)) + TimeSpan.FromHours(1);
            decimal Number(int field) => decimal.Parse(fields[field], CultureInfo.InvariantCulture);
            yield return new Bar(hourly, instrument.MakePrice(Number(1)), instrument.MakePrice(Number(2)), instrument.MakePrice(Number(3)),
                instrument.MakePrice(Number(4)), instrument.MakeQuantity(Number(5)), closes, closes);
        }
    }
}
