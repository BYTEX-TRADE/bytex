using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace ListingFade.Tool;

/// <summary>Downloads the pinned files of one run, writes them to a catalog and writes the run's configuration.</summary>
public static class Prepare
{
    public const string Venue = "BINANCE";
    public const string HedgeSymbol = "BTCUSDT-PERP";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, NewLine = "\n" };

    public static async Task<int> RunAsync(Options options)
    {
        string period = options.Get("period", "holdout");
        string series = options.Get("series", "listing");
        bool everySettlement = options.Get("funding", "daily") switch
        {
            "daily" => false,
            "settlement" => true,
            string other => throw new ArgumentException($"--funding is daily or settlement, not '{other}'."),
        };

        string name = options.Get("name", series == "listing" ? period : $"{period}-{series}");
        if (name is "holdout" or "development" && (name != period || series != "listing" || options.ChangesTheRun))
        {
            throw new ArgumentException($"'{name}' is the name of the shipped rules. Give this variant its own with --name.");
        }

        JsonObject rules = Payload(options);
        int days = rules["waitDays"]!.GetValue<int>() + rules["holdDays"]!.GetValue<int>() + 2;
        IReadOnlyList<Window> pins = Window.Load($"{Program.EntryRoot}/checksums.csv");
        int length = pins.Where(w => w.Period == period && w.Series == series && w.Days >= days).Select(w => w.Days).Order().FirstOrDefault();
        if (length == 0)
        {
            throw new ArgumentException($"No pinned files cover {days} days of {period} {series}.");
        }

        Window hedge = pins.Single(w => w.Period == period && w.Series == Window.HedgeSeries && w.Days == length);
        Dictionary<string, Window> windows = pins.Where(w => w.Period == period && w.Series == series && w.Days == length).ToDictionary(w => w.Symbol, StringComparer.Ordinal);
        IReadOnlyList<UniverseRow> universe = UniverseRow.LoadIncluded($"{Program.EntryRoot}/universe.csv").Where(r => r.Period == period).ToList();

        string catalog = $"{Program.DataRoot}/{period}-{series}-{length}d{(everySettlement ? "-settlement" : string.Empty)}";
        if (!File.Exists($"{catalog}/complete.txt"))
        {
            await BuildCatalogAsync(catalog, hedge, windows, universe, everySettlement);
        }

        MarketArchive built = new(catalog);
        string config = Configuration(name, catalog, universe.Select(r => windows[r.Symbol].InstrumentSymbol).Where(s => built.Instrument(Key(s)) is not null), options);
        string path = $"{Program.DataRoot}/{name}.json";
        await File.WriteAllTextAsync(path, config);
        Console.WriteLine($"catalog        {catalog}");
        Console.WriteLine($"configuration  {path}");
        if (name != "holdout")
        {
            return 0;
        }

        bool same = File.Exists($"{Program.EntryRoot}/backtest.json") && (await File.ReadAllTextAsync($"{Program.EntryRoot}/backtest.json")).ReplaceLineEndings("\n") == config;
        Console.WriteLine($"{(same ? "PASS" : "FAIL")}  backtest.json is what universe.csv and the strategy defaults produce");
        return same ? 0 : 1;
    }

    /// <summary>Sums the settlements of each UTC day at the midnight that ends it. A position held for whole days pays the same.</summary>
    public static IEnumerable<(UnixNanos Time, decimal Rate)> PerDay(IEnumerable<(UnixNanos Time, decimal Rate)> settlements) =>
        settlements.GroupBy(s => s.Time.CeilTo(UnixNanos.NanosPerDay)).OrderBy(g => g.Key).Select(g => (g.Key, g.Sum(s => s.Rate)));

    /// <summary>
    /// Drops the untraded candles a contract prints between its last trade and its removal. No order can fill in them,
    /// so the strategy's exit for silent contracts books the last traded candle in place of the venue's settlement.
    /// </summary>
    public static List<Candle> WithoutHaltedTail(IEnumerable<Candle> candles)
    {
        List<Candle> kept = candles.ToList();
        kept.RemoveRange(kept.FindLastIndex(c => c.Volume > 0m) + 1, kept.Count - kept.FindLastIndex(c => c.Volume > 0m) - 1);
        return kept;
    }

    public static MarketKey Key(string symbol) => new(new Symbol(symbol), new Venue(Venue));

    private static async Task BuildCatalogAsync(string catalog, Window hedge, Dictionary<string, Window> windows, IReadOnlyList<UniverseRow> universe, bool everySettlement)
    {
        List<Window> all = [hedge, .. universe.Select(r => windows[r.Symbol])];
        Archive archive = new($"{Program.DataRoot}/archive");
        long started = Environment.TickCount64;
        int fetched = await archive.FetchAsync(all.SelectMany(w => w.Files).ToList());
        Console.WriteLine($"downloaded     {fetched} files in {(Environment.TickCount64 - started) / 1000} s");
        all.ForEach(archive.Check);
        Console.WriteLine($"PASS  SHA-256 of {all.Count} file windows");

        if (Directory.Exists(catalog))
        {
            Directory.Delete(catalog, recursive: true);
        }

        MarketArchive target = new(catalog);
        List<Instrument> instruments = [];
        UnixNanos hedgeStart = At(new DateTimeOffset(universe[0].FirstDay.Year, universe[0].FirstDay.Month, 1, 0, 0, 0, TimeSpan.Zero).AddDays(-1));
        await WriteAsync(hedge, hedgeStart, At(universe[^1].FirstDay.AddDays(hedge.Days)));
        foreach (UniverseRow row in universe)
        {
            Window window = windows[row.Symbol];

            // A stand-in starts at noon of the listing day, which gives it the entry day of the listing it replaces.
            DateTimeOffset start = window.Symbol == window.Contract ? row.FirstDay : row.FirstDay.AddHours(12);
            await WriteAsync(window, At(start), At(row.FirstDay.AddDays(window.Days)));
        }

        await target.WriteInstrumentsAsync(instruments);
        await File.WriteAllTextAsync($"{catalog}/complete.txt", "built by prepare\n");

        async Task WriteAsync(Window window, UnixNanos start, UnixNanos end)
        {
            List<Candle> candles = WithoutHaltedTail(archive.Candles(window).Where(c => c.Close > start && c.Close <= end));
            if (candles.Count == 0)
            {
                Console.WriteLine($"note  {window.Contract} did not trade in the window of {window.Symbol} and is left out");
                return;
            }

            Instrument instrument = Describe(window, candles);
            instruments.Add(instrument);
            CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
            await target.WriteBarsAsync(candles.Select(c => new Bar(series, instrument.MakePrice(c.Open), instrument.MakePrice(c.High), instrument.MakePrice(c.Low), instrument.MakePrice(c.Last), instrument.MakeQuantity(c.Volume), c.Close, c.Close)));

            IEnumerable<(UnixNanos Time, decimal Rate)> settlements = archive.Funding(window).Where(f => f.Time > start && f.Time <= end);
            await target.WriteFundingRatesAsync((everySettlement ? settlements : PerDay(settlements)).Select(f => new FundingRateUpdate(instrument.Id, f.Rate, null, f.Time, f.Time)));
        }
    }

    private static UnixNanos At(DateTimeOffset time) => UnixNanos.FromDateTimeOffset(time);

    /// <summary>
    /// Tick and lot are read from the decimals the archive prints, because a delisted contract no longer has a
    /// published specification. Margin is set to full notional: the run borrows nothing.
    /// </summary>
    private static CryptoPerpetual Describe(Window window, IReadOnlyList<Candle> candles)
    {
        byte price = candles.SelectMany(c => new[] { c.Open, c.High, c.Low, c.Last }).Max(Decimals);
        byte size = candles.Max(c => Decimals(c.Volume));
        Quantity step = new(Step(size), size);
        return new CryptoPerpetual(new InstrumentSpec
        {
            Id = Key(window.InstrumentSymbol),
            RawSymbol = new Symbol(window.Contract),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            BaseCurrency = Currency.FromCode(window.Contract[..^4]),
            QuoteCurrency = Currencies.USDT,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = price,
            SizePrecision = size,
            PriceIncrement = new Price(Step(price), price),
            SizeIncrement = step,
            MinQuantity = step,
            MarginInit = 1m,
            MarginMaint = 0.05m,
            MarginSource = MarginSource.AdapterDefault,
        });
    }

    private static decimal Step(byte decimals) => new(1, 0, 0, false, decimals);

    private static byte Decimals(decimal value)
    {
        string text = value.ToString("0.############", CultureInfo.InvariantCulture);
        int point = text.IndexOf('.', StringComparison.Ordinal);
        return (byte)(point < 0 ? 0 : text.Length - point - 1);
    }

    /// <summary>The shipped parameters with the changes asked for, refused when the strategy could not read them.</summary>
    private static JsonObject Payload(Options options)
    {
        JsonObject payload = new()
        {
            ["strategyId"] = "ListingFade-001",
            ["hedgeMarketKey"] = Key(HedgeSymbol).ToString(),
            ["waitDays"] = 3,
            ["holdDays"] = 30,
            ["stopFraction"] = 0.5m,
            ["riskPerName"] = 0.01m,
            ["maxNames"] = 10,
            ["maxGrossExposure"] = 0.5m,
            ["monthlyLossLimit"] = 0.03m,
            ["maxDataGapHours"] = 24,
            ["hedgeRatio"] = 1m,
        };
        foreach ((string key, decimal value) in options.Parameters)
        {
            JsonValue current = payload[key]?.AsValue() ?? throw new ArgumentException($"The strategy has no parameter '{key}'.");
            bool whole = current.TryGetValue(out int _);
            if (whole && value % 1m != 0m)
            {
                throw new ArgumentException($"'{key}' takes a whole number, not {value.ToString(CultureInfo.InvariantCulture)}.");
            }

            payload[key] = whole ? JsonValue.Create((int)value) : JsonValue.Create(value);
        }

        return payload;
    }

    public static string Configuration(string name, string catalog, IEnumerable<string> symbols, Options options)
    {
        JsonObject payload = Payload(options);
        JsonObject venue = new()
        {
            ["venue"] = Venue,
            ["omsType"] = "netting",
            ["accountType"] = "margin",
            ["startingBalances"] = new JsonArray("100000 USDT"),
            ["defaultLeverage"] = 1,
            ["barExecution"] = options.Get("bar-execution", "ohlcPath"),
            ["barVolumeShare"] = options.Get("volume-share", "0.1") is "off" ? null : decimal.Parse(options.Get("volume-share", "0.1"), CultureInfo.InvariantCulture),
            ["fees"] = new JsonObject
            {
                ["mode"] = "custom",
                ["maker"] = 0.0002m,
                ["taker"] = decimal.Parse(options.Get("taker-fee", "0.0005"), CultureInfo.InvariantCulture),
            },
        };

        JsonObject run = new()
        {
            ["engine"] = new JsonObject
            {
                ["runId"] = $"listing-fade-{name}",
                ["tradingRuntime"] = new JsonObject
                {
                    ["moduleHostId"] = "BACKTESTER-001",
                    ["environment"] = "backtest",
                    ["loadState"] = false,
                    ["saveState"] = false,
                    ["orderCoordinator"] = new JsonObject { ["logEvents"] = false },
                    ["orderPolicy"] = new JsonObject
                    {
                        ["limits"] = new JsonObject
                        {
                            ["maxOpenPositions"] = payload["maxNames"]!.GetValue<int>() + 1, // every name and the hedge
                            ["maxExposure"] = "60%",
                            ["maxDrawdown"] = "15%",
                            ["drawdownBaseline"] = "sinceHigh",
                            ["onLossLimit"] = "flatten",
                        },
                    },
                },
            },
            ["venues"] = new JsonArray(venue),
            ["strategies"] = new JsonArray(new JsonObject
            {
                ["providerId"] = "bytex.importable",
                ["name"] = typeof(ListingFadeStrategy).FullName,
                ["payload"] = payload,
            }),
            ["data"] = "@data",
        };

        // Funding is listed first and the hedge before the shorts: at equal stamps the engine replays entries in this
        // order, so a position pays the settlement it was held into and a short is sized against a fresh hedge price.
        List<MarketKey> keys = [Key(HedgeSymbol), .. symbols.Select(Key)];
        IEnumerable<string> entries = keys.Select(k => Entry("funding", "marketKey", k.ToString()))
            .Concat(keys.Select(k => Entry("bars", "candleSeries", new CandleSeries(k, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last)).ToString())));
        StringBuilder data = new StringBuilder("[\n    ").AppendJoin(",\n    ", entries).Append("\n  ]");
        return run.ToJsonString(Indented).Replace("\"@data\"", data.ToString(), StringComparison.Ordinal) + "\n";

        string Entry(string kind, string field, string value) =>
            $$"""{ "catalogPath": "./{{catalog}}", "dataKind": "{{kind}}", "{{field}}": "{{value}}" }""";
    }
}
