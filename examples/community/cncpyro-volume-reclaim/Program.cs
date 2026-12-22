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

// Keep network access in the optional catalog builder. The strategy itself never fetches data.
internal static class Program
{
    private const string Home = "bin/reclaim";
    internal const string Entry = "examples/community/cncpyro-volume-reclaim";
    private const string ForwardDigest = "40EB2469285B922CDA9D98E290D8269EFE6F04984352051D6C6D5FBA660BE0A0";
    private const string FixtureDigest = "A96020134DC6701E3ACDE44AD7021316C1D5306ED9304A14729D73941EE0DA23";
    private const long July = 1_782_864_000; // 2026-07-01 00:00 UTC, excluded
    private const int Step = 21_600;
    private const long Start = 1_735_689_600; // 2025-01-01 00:00 UTC
    private const long End = 1_767_225_600; // 2026-01-01 00:00 UTC, excluded
    private const string Expected = "3E6DE3C2FDAF178F8228CF0A59F0EA6419309B4F064B57B431348C64E3937C09";

    internal static async Task<int> Main(string[] args)
    {
        if (args is ["check"])
        {
            Checks.Run();
            return 0;
        }

        if (args is ["verify", var report])
        {
            Checks.Compare(report);
            return 0;
        }

        bool forward = args is ["forward"];
        bool example = args is ["fixture"];
        if ((!forward && !example && args is not ["prepare"]) || !File.Exists("Bytex.slnx"))
        {
            Console.Error.WriteLine("From repo root: check | fixture | prepare | forward | verify <result.json>");
            return 2;
        }

        Directory.CreateDirectory(Home);
        string expected = example ? FixtureDigest : forward ? ForwardDigest : Expected;
        var rows = example ? Fixture() : await Download(forward ? End : Start, forward ? July : End);
        var text = new StringBuilder();
        foreach (var (t, row) in rows)
        {
            text.Append(t.ToString(CultureInfo.InvariantCulture));
            foreach (var value in row)
            {
                text.Append(',').Append(value.ToString("G29", CultureInfo.InvariantCulture));
            }

            text.Append('\n');
        }

        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
        Console.WriteLine(FormattableString.Invariant($"{rows.Count} candles. SHA256 {digest}"));
        if (!digest.Equals(expected, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Archive differs from the reviewed snapshot. Do not compare results.");
        }

        string dir = Path.Combine(Home, digest[..16]);
        var instrument = new CurrencyPair(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("BTCUSD"), new Venue("SIM")),
            AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
            BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USD,
            PriceIncrement = new Price(0.01m, 2), PricePrecision = 2,
            SizeIncrement = new Quantity(0.00000001m, 8), SizePrecision = 8,
            MinQuantity = new Quantity(0.00001m, 8), MakerFee = 0.001m, TakerFee = 0.001m,
        });
        var series = new CandleSeries(instrument.Id, new SamplingRule(6, SamplingMethod.Hour, PriceType.Last));
        // The exchange stamps opens. Bytex sees the complete candle only at its right edge.
        var bars = rows.Select(kv =>
        {
            var r = kv.Value;
            var endTime = UnixNanos.FromSeconds(kv.Key + Step);
            return new Bar(series, instrument.MakePrice(r[2]), instrument.MakePrice(r[1]),
                instrument.MakePrice(r[0]), instrument.MakePrice(r[3]), instrument.MakeQuantity(r[4]), endTime, endTime);
        });
        if (!Directory.Exists(dir))
        {
            string staging = dir + ".pending-" + Guid.NewGuid().ToString("N");
            var catalog = new MarketArchive(staging);
            await catalog.WriteInstrumentsAsync([instrument]);
            await catalog.WriteBarsAsync(bars);
            Directory.Move(staging, dir);
        }

        // Point the CLI at one plugin, never at the directory full of dependency assemblies.
        Directory.CreateDirectory(Path.Combine(Home, "plugin"));
        File.Copy(typeof(Program).Assembly.Location, Path.Combine(Home, "plugin", "VolumeReclaim.dll"), true);
        WriteComparisons(forward, example);
        Console.WriteLine($"Prepared {series} in {dir}");
        return 0;
    }

    private static SortedDictionary<long, decimal[]> Fixture()
    {
        // Analytic OHLCV path. No trading performance is inferred from it.
        var rows = new SortedDictionary<long, decimal[]>();
        void Add(decimal low, decimal close, decimal volume)
        {
            rows.Add(Start + rows.Count * Step, [low, close + 1m, low, close, volume]);
        }

        for (int i = 0; i < 12; i++)
        {
            Add(100m, 101m, 10m);
        }

        Add(96m, 101m, 12m); // failed break
        Add(101m, 103m, 5m);
        Add(100m, 102m, 30m); // touch erases the five
        Add(101m, 103m, 7m);
        Add(101m, 104m, 5m); // confirmation
        Add(104m, 105m, 10_000m); // entry one bar later
        Add(105m, 120m, 10_000m); // target
        Add(115m, 119m, 10_000m); // exit one bar later
        return rows;
    }

    // Each diagnostic starts from the submitted configuration and changes one assumption.
    private static void WriteComparisons(bool forward, bool example)
    {
        string original = File.ReadAllText(Path.Combine(Entry, "backtest.json"));
        string[] comparisons = example ? ["fixture"] : forward ? ["forward"] : ["no-turnover", "first-cap", "double-fees"];
        foreach (string id in comparisons)
        {
            var run = JsonNode.Parse(original)!;
            run["engine"]!["runId"] = id;
            var parameters = run["strategies"]![0]!["payload"]!;
            switch (id)
            {
                case "no-turnover":
                    parameters["requireTurnover"] = false;
                    break;
                case "first-cap":
                    parameters["notionalCap"] = 1200;
                    break;
                case "double-fees":
                    run["venues"]![0]!["fees"] = new JsonObject
                    {
                        ["mode"] = "custom", ["maker"] = 0.002m, ["taker"] = 0.002m,
                    };
                    break;
                case "fixture":
                    run["data"]![0]!["catalogPath"] = "./" + Home + "/" + FixtureDigest[..16];
                    parameters["exitAt"] = Start + 20 * Step;
                    break;
                case "forward":
                    run["data"]![0]!["catalogPath"] = "./" + Home + "/" + ForwardDigest[..16];
                    parameters["exitAt"] = July;
                    break;
            }

            File.WriteAllText(Path.Combine(Home, id + ".json"), run.ToJsonString());
        }
    }

    private static async Task<SortedDictionary<long, decimal[]>> Download(long first, long end)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VolumeReclaim/1.0");
        var rows = new SortedDictionary<long, decimal[]>();
        for (long from = first; from < end; from += 250 * Step)
        {
            long until = Math.Min(end, from + 250 * Step);
            string path = Path.Combine(Home, from.ToString(CultureInfo.InvariantCulture) + ".json");
            if (!File.Exists(path))
            {
                string url = "https://api.exchange.coinbase.com/products/BTC-USD/candles?granularity=21600"
                    + "&start=" + Stamp(from) + "&end=" + Stamp(until);
                var bytes = await http.GetByteArrayAsync(url);
                using var page = JsonDocument.Parse(bytes);
                if (page.RootElement.ValueKind != JsonValueKind.Array)
                {
                    throw new InvalidDataException("Expected candle array");
                }

                await File.WriteAllBytesAsync(path, bytes);
                await Task.Delay(500);
            }

            using var data = JsonDocument.Parse(await File.ReadAllBytesAsync(path));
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

        if (rows.Count != (end - first) / Step)
        {
            throw new InvalidDataException("Incomplete candle history");
        }

        return rows;
    }

    private static string Stamp(long t) =>
        Uri.EscapeDataString(DateTimeOffset.FromUnixTimeSeconds(t).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
}
