using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace FixedForFloating.Tool;

/// <summary>Downloads the pinned Binance Vision files, checks them and builds the catalog the backtest reads.</summary>
internal static class Archive
{
    private const string Source = "https://data.binance.vision/data/futures/um/monthly/";
    private const int Downloads = 6;
    private const int Attempts = 5;
    private const long MillisecondsPerHour = 3_600_000;

    /// <summary>
    /// Written last, so a catalog without it was never finished. It holds the lines to print again and, at the end,
    /// what the catalog was built from.
    /// </summary>
    private const string Marker = "complete.txt";

    /// <summary>Binance delivers its quarterly futures at 08:00 UTC on the date in the symbol.</summary>
    private static readonly TimeSpan DeliveryTime = TimeSpan.FromHours(8);

    private sealed record Pinned(string Sha256, string Path)
    {
        /// <summary>BTCUSDT or BTCUSDT_250328, from klines/{symbol}/1h/{file} and fundingRate/{symbol}/{file}.</summary>
        public string Symbol => Path.Split('/')[1];

        public bool IsFunding => Path.StartsWith("fundingRate/", StringComparison.Ordinal);

        public string Month => System.IO.Path.GetFileNameWithoutExtension(Path)[^7..];
    }

    public static async Task<int> PrepareAsync(string manifest, string archive, string catalog, string? until, TextWriter output)
    {
        List<Pinned> files = [.. File.ReadLines(manifest)
            .Select(line => line.Split("  ", 2))
            .Select(parts => new Pinned(parts[0], parts[1]))
            .Where(file => until is null || string.CompareOrdinal(file.Month, until) <= 0)];
        byte[] list = Encoding.UTF8.GetBytes(string.Join('\n', files.Select(file => $"{file.Sha256}  {file.Path}")));
        string source = $"Built from {files.Count} pinned files, list {Convert.ToHexStringLower(SHA256.HashData(list))}";
        string marker = Path.Combine(catalog, Marker);
        if (File.Exists(marker) && await File.ReadAllLinesAsync(marker) is [.. var done, var built] && built == source)
        {
            await output.WriteLineAsync($"{catalog} is complete already. Nothing to download or build. To build it again, delete that directory.\n{string.Join('\n', done)}");
            return 0;
        }

        Directory.CreateDirectory(archive);
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };
        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = Downloads },
            async (file, ct) => await FetchAsync(http, file, archive, ct));
        await output.WriteLineAsync($"{files.Count} files match their pinned SHA-256.");
        if (Directory.Exists(catalog))
        {
            await output.WriteLineAsync($"{catalog} was not finished or was built from other files. Building it again.");
            Directory.Delete(catalog, recursive: true);
        }

        MarketArchive store = new(catalog);
        using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int bars = 0;
        int rates = 0;
        foreach (IGrouping<string, Pinned> symbol in files.GroupBy(file => file.Symbol).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            List<string[]> candles = [.. Rows(symbol.Where(file => !file.IsFunding), archive)];
            Instrument instrument = Describe(symbol.Key, Milliseconds(candles[0][0]));
            List<Bar> series = [.. Bars(instrument, candles)];
            List<FundingRateUpdate> funding = [.. Funding(instrument, Rows(symbol.Where(file => file.IsFunding), archive))];
            await store.WriteInstrumentsAsync([instrument]);
            await store.WriteBarsAsync(series);
            await store.WriteFundingRatesAsync(funding);
            foreach (Bar bar in series)
            {
                digest.AppendData(Encoding.UTF8.GetBytes($"{bar}\n"));
            }

            foreach (FundingRateUpdate rate in funding)
            {
                digest.AppendData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{rate.MarketKey},{rate.Rate},{rate.EventTime}\n")));
            }

            bars += series.Count;
            rates += funding.Count;
        }

        string[] contents = [string.Create(CultureInfo.InvariantCulture, $"{bars} hourly bars and {rates} funding rates"), $"Content digest {Convert.ToHexStringLower(digest.GetHashAndReset())}"];
        await File.WriteAllLinesAsync(marker, [.. contents, source]);
        await output.WriteLineAsync(string.Join('\n', contents));
        return 0;
    }

    private static async Task FetchAsync(HttpClient http, Pinned file, string archive, CancellationToken ct)
    {
        string path = Path.Combine(archive, Path.GetFileName(file.Path));
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (!File.Exists(path))
                {
                    byte[] content = await http.GetByteArrayAsync(Source + file.Path, ct);
                    await File.WriteAllBytesAsync(path, content, ct);
                }

                string actual = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(path, ct)));
                if (actual == file.Sha256)
                {
                    return;
                }

                File.Delete(path);
                throw new InvalidDataException($"{file.Path} has SHA-256 {actual}, pinned {file.Sha256}. Binance may have reissued the file.");
            }
            catch (Exception e) when (attempt < Attempts && !ct.IsCancellationRequested && e is HttpRequestException or IOException or InvalidDataException or TaskCanceledException)
            {
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), ct);
            }
        }
    }

    /// <summary>Data rows of the files in month order. Some of the archive's files have a header line and some do not.</summary>
    private static IEnumerable<string[]> Rows(IEnumerable<Pinned> files, string archive)
    {
        foreach (Pinned file in files.OrderBy(file => file.Month, StringComparer.Ordinal))
        {
            using ZipArchive zip = ZipFile.OpenRead(Path.Combine(archive, Path.GetFileName(file.Path)));
            using StreamReader reader = new(zip.Entries.Single().Open());
            while (reader.ReadLine() is { } line)
            {
                if (line.Length > 0 && char.IsAsciiDigit(line[0]))
                {
                    yield return line.Split(',');
                }
            }
        }
    }

    private static Instrument Describe(string symbol, long firstOpen)
    {
        string[] parts = symbol.Split('_');
        bool dated = parts.Length == 2;
        Currency underlying = Currency.FromCode(parts[0][..^Currencies.USDT.Code.Length]);
        byte decimals = dated && underlying == Currencies.BTC ? (byte)1 : (byte)2;
        InstrumentSpec spec = new()
        {
            Id = new MarketKey(new Symbol(dated ? symbol : $"{symbol}-PERP"), new Venue("BINANCE")),
            RawSymbol = new Symbol(symbol),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = dated ? InstrumentClass.Future : InstrumentClass.Swap,
            BaseCurrency = underlying,
            QuoteCurrency = Currencies.USDT,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = decimals,
            PriceIncrement = new Price(decimals == 1 ? 0.1m : 0.01m, decimals),
            SizePrecision = 3,
            SizeIncrement = new Quantity(0.001m, 3),
            MarginInit = 0.05m,
            MarginMaint = 0.025m,
            MakerFee = 0.0002m,
            TakerFee = 0.0005m,
        };
        if (!dated)
        {
            return new CryptoPerpetual(spec);
        }

        DateTime delivery = DateTime.ParseExact(parts[1], "yyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        return new CryptoFuture(spec, underlying, UnixNanos.FromMilliseconds(firstOpen), UnixNanos.FromDateTime(delivery + DeliveryTime));
    }

    /// <summary>Bars stamped at their close. The archive goes on repeating the last price after delivery; those are dropped.</summary>
    private static IEnumerable<Bar> Bars(Instrument instrument, IEnumerable<string[]> rows)
    {
        CandleSeries series = FixedForFloatingStrategy.HourlyBars(instrument.Id);
        UnixNanos last = instrument is CryptoFuture future ? future.Expiration : UnixNanos.MaxValue;
        UnixNanos previous = UnixNanos.Zero;
        foreach (string[] row in rows)
        {
            UnixNanos close = UnixNanos.FromMilliseconds(Milliseconds(row[0]) + MillisecondsPerHour);
            if (close > last)
            {
                yield break;
            }

            if (close <= previous)
            {
                throw new InvalidDataException($"{instrument.Id} has bars out of order at {close}.");
            }

            previous = close;
            yield return new Bar(series, Exact(row[1]), Exact(row[2]), Exact(row[3]), Exact(row[4]), new Quantity(Number(row[5]), instrument.SizePrecision), close, close);
        }

        Price Exact(string text) => new(Number(text), instrument.PricePrecision);
    }

    /// <summary>calc_time is a few milliseconds after the settlement it belongs to, so it is put back on the hour.</summary>
    private static IEnumerable<FundingRateUpdate> Funding(Instrument instrument, IEnumerable<string[]> rows)
    {
        foreach (string[] row in rows)
        {
            UnixNanos settled = UnixNanos.FromMilliseconds(Milliseconds(row[0]) / MillisecondsPerHour * MillisecondsPerHour);
            yield return new FundingRateUpdate(instrument.Id, Number(row[2]), null, settled, settled);
        }
    }

    private static long Milliseconds(string text) => long.Parse(text, CultureInfo.InvariantCulture);

    private static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
}
