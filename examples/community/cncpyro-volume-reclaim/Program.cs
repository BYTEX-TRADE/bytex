using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace VolumeReclaim;

internal static class Program
{
    internal const string Home = "bin/reclaim-v2";
    internal const string Entry = "examples/community/cncpyro-volume-reclaim";
    private const int Step = 21_600;
    private const long Start = 1_609_459_200; // 2021-01-01 UTC
    private const long End = 1_796_083_200; // 2026-12-01 UTC, exclusive
    private const string Expected = "6EF00CCD91A985FD29D7A34FFFC328776415830396B0E5D403FA379B9D84BDC8";
    private static readonly long[] Cuts =
    [
        Start, 1640995200, 1672531200, 1704067200, 1735689600, 1767225600, 1782864000, End,
    ];
    internal static readonly string[] Years = ["2021", "2022", "2023", "2024", "2025", "2026H1", "2026JulNov"];

    internal static async Task<int> Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (!File.Exists("Bytex.slnx"))
        {
            Console.Error.WriteLine("Run from the Bytex repository root.");
            return 2;
        }

        Directory.CreateDirectory(Home);
        switch (args)
        {
            case ["check"]:
                Checks.Run();
                return 0;
            case ["verify", var result]:
                Checks.Compare(result);
                return 0;
            case ["compare", var output]:
                Checks.CompareBars(output);
                return 0;
            case ["verify-fixture", var directory]:
                Checks.ExamplesMatch(directory);
                return 0;
            case ["fixture"]:
                foreach (string example in Checks.Examples)
                {
                    await Catalog(example, Checks.Fixture(example));
                }

                break;
            case ["recent"]:
                await Catalog("hourly-recent", await Bitstamp(3600, Start, End),
                    "3D233DE54A25F5DEBCB0483C80F20E3DA12C00F85E7C9BE52DA481AD78608BA0", minutes: 60);
                await Catalog("quarter-recent", await Bitstamp(900, Start, End),
                    "7B848AFC212CB00056B850D2F7E96EBBE4F68C5CB1F744FAEB87E0A8B577EC3C", minutes: 15);
                break;
            case ["resolution"]:
                await Catalog("hourly", await Bitstamp(3600, 1514764800, Start),
                    "96460F376579541840A8397EDC6DBBE82F552937EDA2262B849E572D6C4516A5", minutes: 60);
                await Catalog("quarter", await Bitstamp(900, 1514764800, Start),
                    "4A0BD5AE8FED403D6BCC3E51FF30217A001AC07A68710B8043B7AC467F4F09C5", minutes: 15);
                break;
            case ["prepare"]:
            case ["history"]:
                var btc = await Download("BTC-USD", Cuts);
                await Catalog("volume-reclaim", btc, Expected);
                if (args[0] == "history")
                {
                    for (int i = 0; i < Years.Length; i++)
                    {
                        var block = btc.Where(kv => kv.Key >= Cuts[i] && kv.Key < Cuts[i + 1]);
                        await Catalog(Years[i], new(block.ToDictionary()));
                    }

                    await Catalog("eth", await Download("ETH-USD", [Start, End]),
                        "CBCB07D4C3B59C09981623835E6B737DB1174839738F35B5B3225FF37D4E638E", "ETHUSD");
                    await Catalog("early", await Download("BTC-USD", [1514764800, 1533859200]),
                        "6B250B988DCDC19ED5A51991A859EB9D32729345D82D6D6B93D0407A69B60307");
                    await Catalog("late", await Download("BTC-USD", [1533945600, Start]),
                        "FF5EAE80427B00E71A0B35139FE7C193C86DC0D715CB8FCC18F48D55DDE20F04");
                }

                break;
            default:
                Console.Error.WriteLine("Use check | fixture | verify-fixture <output-dir> | prepare | history | resolution | recent | compare <output-dir> | verify <result.json>.");
                return 2;
        }

        Directory.CreateDirectory(Path.Combine(Home, "plugin"));
        File.Copy(typeof(Program).Assembly.Location, Path.Combine(Home, "plugin", "VolumeReclaim.dll"), true);
        return 0;
    }

    private static async Task Catalog(string id, SortedDictionary<long, decimal[]> rows, string? expected = null,
        string symbol = "BTCUSD", int minutes = 360)
    {
        long end = rows.Last().Key + minutes * 60;
        var text = new StringBuilder();
        foreach (var (t, row) in rows)
        {
            text.Append(t);
            foreach (var value in row)
            {
                text.Append(',').Append(value.ToString("G29", CultureInfo.InvariantCulture));
            }

            text.Append('\n');
        }

        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
        Console.WriteLine($"{id} {rows.Count} bars. SHA256 {digest}");
        if (expected is not null && digest != expected)
        {
            throw new InvalidDataException("Archive differs from the reviewed snapshot.");
        }

        string dir = Path.Combine(Home, digest[..16]);
        var instrument = new CurrencyPair(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol(symbol), new Venue("SIM")),
            AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
            BaseCurrency = symbol == "BTCUSD" ? Currencies.BTC : Currencies.ETH, QuoteCurrency = Currencies.USD,
            PriceIncrement = new Price(0.01m, 2), PricePrecision = 2,
            SizeIncrement = new Quantity(0.00000001m, 8), SizePrecision = 8,
            MinQuantity = new Quantity(0.00001m, 8), MakerFee = 0.001m, TakerFee = 0.001m,
        });
        var rule = minutes == 15 ? new SamplingRule(15, SamplingMethod.Minute, PriceType.Last) :
            new SamplingRule(minutes / 60, SamplingMethod.Hour, PriceType.Last);
        var series = new CandleSeries(instrument.Id, rule);
        if (!Directory.Exists(dir))
        {
            string staging = dir + ".pending-" + Guid.NewGuid().ToString("N");
            var catalog = new MarketArchive(staging);
            await catalog.WriteInstrumentsAsync([instrument]);
            await catalog.WriteBarsAsync(rows.Select(kv =>
            {
                var r = kv.Value;
                var ts = UnixNanos.FromSeconds(kv.Key + minutes * 60);
                return new Bar(series, instrument.MakePrice(r[2]), instrument.MakePrice(r[1]),
                    instrument.MakePrice(r[0]), instrument.MakePrice(r[3]), instrument.MakeQuantity(r[4]), ts, ts);
            }));
            Directory.Move(staging, dir);
        }

        var stored = await new MarketArchive(dir).BarsAsync(series);
        if (stored.Count != rows.Count || !stored.Zip(rows).All(pair =>
        {
            var bar = pair.First;
            var (t, r) = pair.Second;
            return bar.EventTime == UnixNanos.FromSeconds(t + minutes * 60) &&
                bar.Low.Value == r[0] && bar.High.Value == r[1] && bar.Open.Value == r[2] &&
                bar.Close.Value == r[3] && bar.Volume == instrument.MakeQuantity(r[4]);
        }))
        {
            throw new InvalidDataException("Catalog data mismatch. Prepare in a clean checkout.");
        }

        void Write(string name, string path = "ohlcPath", bool weighted = true, int week = 28, decimal? fee = null)
        {
            var run = JsonNode.Parse(File.ReadAllText(Path.Combine(Entry, "backtest.json")))!;
            run["engine"]!["runId"] = name;
            var data = run["data"]![0]!;
            var parameters = run["strategies"]![0]!["payload"]!;
            data["catalogPath"] = "./" + Home + "/" + digest[..16];
            data["candleSeries"] = series.ToString();
            parameters["marketKey"] = instrument.Id.ToString();
            parameters["candleSeries"] = series.ToString();
            parameters["exitAt"] = end;
            parameters["barMinutes"] = minutes;
            parameters["weekBars"] = week;
            parameters["weighted"] = weighted;
            run["venues"]![0]!["barExecution"] = path;
            if (fee.HasValue)
            {
                run["venues"]![0]!["fees"] = new JsonObject { ["mode"] = "custom", ["maker"] = fee, ["taker"] = fee };
            }

            File.WriteAllText(Path.Combine(Home, name + ".json"), run.ToJsonString());
        }

        if (id == "volume-reclaim")
        {
            Write("high", path: "highFirst");
            Write("low", path: "lowFirst");
            Write("closes", path: "closeOnly");
            Write("unweighted", weighted: false);
            Write("shorter", week: 24);
            Write("longer", week: 32);
            Write("twice", fee: 0.002m);
            Write("five", fee: 0.005m);
        }
        else
        {
            Write(id);
        }
    }

    private static async Task<SortedDictionary<long, decimal[]>> Download(string symbol, long[] cuts)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VolumeReclaim/2.0");
        var rows = new SortedDictionary<long, decimal[]>();
        for (int i = 1; i < cuts.Length; i++)
        {
            for (long from = cuts[i - 1]; from < cuts[i]; from += 250 * Step)
            {
                long until = Math.Min(cuts[i], from + 250 * Step);
                string path = Path.Combine(Home, $"{symbol}-{from}-{until}.json");
                string url = $"https://api.exchange.coinbase.com/products/{symbol}/candles?granularity={Step}"
                    + "&start=" + Stamp(from) + "&end=" + Stamp(until);
                using var data = await Page(http, path, url);
                foreach (var record in data.RootElement.EnumerateArray())
                {
                    long t = record[0].GetInt64();
                    if (t < from || t >= until)
                    {
                        continue;
                    }

                    decimal[] r = record.EnumerateArray().Skip(1).Select(v => v.GetDecimal()).ToArray();
                    if (t % Step != 0 || r.Length != 5 || r[0] <= 0 || r[4] <= 0 ||
                        r[0] > Math.Min(r[2], r[3]) || r[1] < Math.Max(r[2], r[3]) || !rows.TryAdd(t, r))
                    {
                        throw new InvalidDataException("Unexpected or duplicate candle");
                    }
                }
            }
        }

        if (rows.Count != (cuts[^1] - cuts[0]) / Step)
        {
            throw new InvalidDataException("Incomplete candle history");
        }

        return rows;
    }

    // Separate market, never an interpolated replacement for missing Coinbase prices.
    private static async Task<SortedDictionary<long, decimal[]>> Bitstamp(int seconds, long first, long end)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VolumeReclaim/2.0");
        var rows = new SortedDictionary<long, decimal[]>();
        for (long from = first; from < end; from += 960 * seconds)
        {
            long until = Math.Min(end, from + 960 * seconds);
            string file = Path.Combine(Home, $"stamp-{seconds}-{from}-{until}.json");
            string url = $"https://www.bitstamp.net/api/v2/ohlc/btcusd/?step={seconds}"
                + $"&limit={(until - from) / seconds}&start={from}&end={until - 1}";
            using var page = await Page(http, file, url);
            foreach (var candle in page.RootElement.GetProperty("data").GetProperty("ohlc").EnumerateArray())
            {
                long t = long.Parse(candle.GetProperty("timestamp").GetString()!, CultureInfo.InvariantCulture);
                if (t < from || t >= until)
                {
                    continue;
                }

                decimal Read(string key) => decimal.Parse(candle.GetProperty(key).GetString()!, CultureInfo.InvariantCulture);
                decimal[] r = [Read("low"), Read("high"), Read("open"), Read("close"), Read("volume")];
                if (t % seconds != 0 || r[0] <= 0 || r[4] < 0 || r[0] > Math.Min(r[2], r[3]) ||
                    r[1] < Math.Max(r[2], r[3]) || !rows.TryAdd(t, r))
                {
                    throw new InvalidDataException($"Check Bitstamp {seconds}s row {t}");
                }
            }
        }

        if (rows.Count != (end - first) / seconds)
        {
            throw new InvalidDataException("Incomplete Bitstamp coverage");
        }

        return rows;
    }

    private static async Task<JsonDocument> Page(HttpClient http, string path, string url)
    {
        if (File.Exists(path))
        {
            return JsonDocument.Parse(await File.ReadAllBytesAsync(path));
        }

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var bytes = await http.GetByteArrayAsync(url);
                var parsed = JsonDocument.Parse(bytes);
                string temporary = path + "." + Guid.NewGuid().ToString("N");
                await File.WriteAllBytesAsync(temporary, bytes);
                File.Move(temporary, path);
                await Task.Delay(500);
                return parsed;
            }
            catch (Exception e) when (attempt < 2 && (e is TaskCanceledException ||
                e is HttpRequestException request && (request.StatusCode is null ||
                    (int)request.StatusCode == 429 || (int)request.StatusCode >= 500)))
            {
                await Task.Delay(2000 * (attempt + 1));
            }
        }
    }

    private static string Stamp(long t) =>
        Uri.EscapeDataString(DateTimeOffset.FromUnixTimeSeconds(t).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
}
