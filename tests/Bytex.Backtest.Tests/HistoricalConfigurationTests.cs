using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Bytex.Backtest.Tests;

public sealed class HistoricalConfigurationTests
{
    private static readonly CandleSeries Series = CandleSeries.Parse("bx-candle:v2/OKX/BTC-USDT-SWAP/minute/1/last/provider");
    private static readonly InstrumentSpec Spec = new()
    {
        Id = Series.MarketKey,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currencies.BTC,
        QuoteCurrency = Currencies.USDT,
        PricePrecision = 1,
        SizePrecision = 4,
        PriceIncrement = new Price(0.1m, 1),
        SizeIncrement = new Quantity(0.0001m, 4),
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
    };

    private const string Inline = """
        {
          "document": {
            "id": "strategy-a", "name": "First", "metadata": { "author": "one" },
            "parameters": [{ "name": "fast", "label": "Fast EMA", "type": "int", "value": "10" }],
            "nodes": [{ "id": "ema", "type": "ind.ema", "params": { "period": { "$param": "fast" } } }]
          },
          "parameterOverrides": { "fast": 12 }
        }
        """;

    private static StrategyDefinition Strategy(string json, string provider = "bytex.document") =>
        new(provider, "display", JsonSerializer.Deserialize<JsonElement>(json));

    private static BacktestRunConfig Run() => new()
    {
        Venues = [new BacktestVenueConfig { Venue = "OKX", StartingBalances = ["10000 USDT"] }],
        Data = [new BacktestDataConfig { CatalogPath = "one", DataKind = "bars", CandleSeries = Series }],
        Strategies = [Strategy(Inline)],
    };

    private static string Hash(BacktestRunConfig run, InstrumentSpec? spec = null) =>
        HistoricalConfiguration.Hash(run, new Dictionary<MarketKey, Instrument> { [Spec.Id] = new CryptoPerpetual(spec ?? Spec) });

    [Fact]
    public void Identity_presentation_storage_and_chunking_do_not_change_the_hash()
    {
        BacktestRunConfig run = Run();
        string expected = Hash(run);
        Assert.Matches("^[0-9A-F]{64}$", expected);
        const string reordered = """
            {
              "strategyId": "Different-001",
              "parameterOverrides": { "fast": 1.20e1 },
              "document": {
                "nodes": [{ "params": { "period": { "$param": "fast" } }, "label": "New", "type": "ind.ema", "id": "ema" }],
                "parameters": [{ "type": "int", "value": "10.000", "name": "fast" }],
                "metadata": { "author": "two" }, "id": "strategy-b", "name": "Second",
                "description": "different", "layout": { "x": 1 }
              }
            }
            """;
        BacktestRunConfig other = Run() with
        {
            Engine = new BacktestEngineConfig { RunId = "batch-001", LogData = true },
            ChunkSize = 17,
            OutputDirectory = "report",
            Data = [run.Data[0] with { DataKind = "BARS", CatalogPath = "vault://session", CatalogRevision = new string('A', 64) }],
            Venues = [run.Venues[0] with { StartingBalances = ["10000.000 USDT"], DefaultLeverage = 1.000m }],
            Strategies = [Strategy(reordered) with { Name = "renamed" }],
        };
        var spec = Spec with
        {
            CreatedTime = new UnixNanos(100),
            EventTime = new UnixNanos(99),
            Info = new Dictionary<string, string> { ["source"] = "elsewhere" },
            MakerFee = 0.0002000m,
        };

        CultureInfo previous = CultureInfo.CurrentCulture;
        var comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        comma.NumberFormat.NumberDecimalSeparator = ",";
        try
        {
            CultureInfo.CurrentCulture = comma;
            Assert.Equal(expected, Hash(other, spec));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void Execution_seed_time_windows_and_instrument_economics_are_bound()
    {
        BacktestRunConfig run = Run();
        BacktestVenueConfig venue = run.Venues[0];
        BacktestDataConfig data = run.Data[0];
        var runtime = run.Engine.TradingRuntime;
        var time = new UnixNanos(60_000_000_000);
        string expected = Hash(run);
        Assert.Equal(42, venue.FillModelSeed);
        Assert.Equal(expected, Hash(run with { Venues = [venue with { FillModelSeed = 42 }] }));
        foreach (var changed in new[]
        {
            run with { Start = time },
            run with { End = time },
            run with { Data = [data with { Start = time }] },
            run with { Data = [data with { End = time }] },
            run with { Data = [data with { CandleSeries = CandleSeries.Parse("bx-candle:v2/OKX/BTC-USDT-SWAP/minute/5/last/provider") }] },
            run with { Data = [data with { CandleSeries = null, MarketKey = Spec.Id, DataKind = "trades" }] },
            run with { ClosePositionsAtEnd = true },
            run with { Venues = [venue with { FillModelSeed = 43 }] },
            run with { Venues = [venue with { ProbSlippage = 0.2m }] },
            run with { Venues = [venue with { StartingBalances = ["9999 USDT"] }] },
            run with { Venues = [venue with { Latency = TimeSpan.FromTicks(1) }] },
            run with { Venues = [venue with { Fees = new FeeSettings { Mode = "fixed", PerFill = 1m } }] },
            run with { Engine = run.Engine with { TradingRuntime = runtime with { OrderPolicy = runtime.OrderPolicy with { Bypass = true } } } },
        })
        {
            Assert.NotEqual(expected, Hash(changed));
        }
        foreach (var changed in new[]
        {
            Spec with { PriceIncrement = new Price(0.2m, 1) },
            Spec with { MinQuantity = new Quantity(0.01m, 4) },
            Spec with { Multiplier = new Quantity(2m, 0) },
            Spec with { MakerFee = 0.002m },
            Spec with { TakerFee = 0.003m },
            Spec with { MarginInit = 0.05m },
            Spec with { IsInverse = true, SettlementCurrency = Currencies.BTC },
        })
        {
            Assert.NotEqual(expected, Hash(run, changed));
        }
    }

    [Fact]
    public void Same_market_and_stream_still_bind_contract_terms_and_family()
    {
        BacktestRunConfig run = Run();
        string Digest(Instrument instrument) => HistoricalConfiguration.Hash(run,
            new Dictionary<MarketKey, Instrument> { [Spec.Id] = instrument });
        var open = new UnixNanos(1);
        var later = new UnixNanos(2);
        var expiry = new UnixNanos(100);
        var extended = new UnixNanos(101);
        var strike = new Price(100m, 1);

        string option = Digest(new OptionContract(Spec, "BTC", OptionKind.Call, strike, open, expiry, "A"));
        Assert.NotEqual(option, Digest(new OptionContract(Spec, "BTC", OptionKind.Put, strike, open, expiry, "A")));
        Assert.NotEqual(option, Digest(new OptionContract(Spec, "BTC", OptionKind.Call, new Price(101m, 1), open, expiry, "A")));
        Assert.NotEqual(option, Digest(new OptionContract(Spec, "ETH", OptionKind.Call, strike, open, expiry, "A")));
        Assert.NotEqual(option, Digest(new OptionContract(Spec, "BTC", OptionKind.Call, strike, later, expiry, "A")));
        Assert.NotEqual(option, Digest(new OptionContract(Spec, "BTC", OptionKind.Call, strike, open, extended, "A")));
        Assert.NotEqual(option, Digest(new OptionContract(Spec, "BTC", OptionKind.Call, strike, open, expiry, "B")));

        string future = Digest(new FuturesContract(Spec, "BTC", open, expiry));
        Assert.NotEqual(future, Digest(new FuturesContract(Spec, "BTC", later, expiry)));
        Assert.NotEqual(future, Digest(new FuturesContract(Spec, "BTC", open, extended)));
        Assert.NotEqual(future, Digest(new FuturesContract(Spec, "ETH", open, expiry)));
        Assert.NotEqual(future, Digest(new FuturesContract(Spec, "BTC", open, expiry, "B")));

        string crypto = Digest(new CryptoFuture(Spec, Currencies.BTC, open, expiry));
        Assert.NotEqual(future, crypto);
        Assert.NotEqual(crypto, Digest(new CryptoFuture(Spec, Currencies.BTC, later, expiry)));
        Assert.NotEqual(crypto, Digest(new CryptoFuture(Spec, Currencies.BTC, open, extended)));
        Assert.NotEqual(crypto, Digest(new CryptoFuture(Spec, Currencies.ETH, open, expiry)));
        Assert.NotEqual(Digest(new Equity(Spec, "A")), Digest(new Equity(Spec, "B")));
        Assert.Throws<InvalidOperationException>(() => Digest(new UnknownInstrument()));
    }

    private sealed class UnknownInstrument : Instrument
    {
        internal UnknownInstrument() : base(Spec) { }
    }

    [Fact]
    public void Inline_graph_parameters_provider_and_strategy_settings_are_bound()
    {
        BacktestRunConfig run = Run();
        string expected = Hash(run);
        foreach (var changed in new[]
        {
            Strategy(Inline.Replace("12", "13", StringComparison.Ordinal)),
            Strategy(Inline.Replace("ind.ema", "ind.sma", StringComparison.Ordinal)),
            Strategy(Inline.Replace("fast", "slow", StringComparison.Ordinal)),
            Strategy(Inline, "custom"),
            Strategy(Inline) with { Config = new StrategyConfig { ManageGtdExpiry = true } },
        })
        {
            Assert.NotEqual(expected, Hash(run with { Strategies = [changed] }));
        }
    }

    [Theory]
    [InlineData(ImportableStrategyProvider.ProviderId)]
    [InlineData("custom")]
    public void Provider_selector_can_change_code_even_with_an_identical_payload(string provider)
    {
        BacktestRunConfig run = Run();
        var first = Strategy("{}", provider) with { Name = "Example.Ema" };
        var second = first with { Name = "Example.Sma" };
        Assert.NotEqual(Hash(run with { Strategies = [first] }), Hash(run with { Strategies = [second] }));
    }

    [Fact]
    public void Opaque_payloads_preserve_types_array_order_and_exact_numbers()
    {
        string Digest(string json) => Hash(Run() with { Strategies = [Strategy(json, "custom")] });
        string expected = Digest("""{"p":[1.00,-0.00],"name":"x"}""");
        Assert.Equal(expected, Digest("""{"name":"x","p":[10e-1,0]}"""));
        Assert.NotEqual(expected, Digest("""{"p":[0,1],"name":"x"}"""));
        Assert.NotEqual(expected, Digest("""{"p":["1",0],"name":"x"}"""));
        Assert.NotEqual(expected, Digest("""{"p":[1,0],"name":"y"}"""));
        Assert.NotEqual(expected, Digest("""{"p":[1.00000000000000000000000000000001,0],"name":"x"}"""));
        Assert.Throws<InvalidDataException>(() => Digest("""{"p":1,"p":2}"""));
    }

    [Fact]
    public void No_hash_is_issued_for_external_or_unresolved_inputs()
    {
        BacktestRunConfig run = Run();
        Assert.Throws<InvalidOperationException>(() => Hash(run with { Strategies = [Strategy("""{"documentPath":"strategy.json"}""")] }));
        Assert.Throws<InvalidOperationException>(() => Hash(run with
        {
            Strategies = [Strategy("""{"document":{"name":"x"},"WarmupHistory":[]}""")],
        }));
        Assert.Throws<InvalidOperationException>(() => Hash(run with
        {
            RuntimeModules = [new RuntimeModuleDefinition("plugin", "module", JsonSerializer.SerializeToElement(new { }))],
        }));
        Assert.Throws<InvalidOperationException>(() => HistoricalConfiguration.Hash(run, new Dictionary<MarketKey, Instrument>()));
    }

    [Fact]
    public void Equivalent_document_shapes_and_payload_or_node_strategy_settings_produce_the_same_hash()
    {
        BacktestRunConfig baseRun = Run();

        // 1. Bare inline document vs wrapped {"document": ...} with empty/omitted parameterOverrides and warmupTimeout.
        const string bareDoc = """
            {
              "id": "strategy-a", "name": "First",
              "parameters": [{ "name": "fast", "type": "int", "value": 10 }],
              "nodes": [{ "id": "ema", "type": "ind.ema", "params": { "period": { "$param": "fast" } } }]
            }
            """;
        const string wrappedDoc = """
            {
              "Document": {
                "parameters": [{ "name": "fast", "type": "int", "value": "10.0" }],
                "nodes": [{ "id": "ema", "type": "ind.ema", "params": { "period": { "$param": "fast" } } }]
              },
              "parameterOverrides": {},
              "warmupTimeout": "00:00:45"
            }
            """;
        Assert.Equal(
            Hash(baseRun with { Strategies = [Strategy(bareDoc)] }),
            Hash(baseRun with { Strategies = [Strategy(wrappedDoc)] }));

        // 2. Behavioral StrategyConfig settings in JSON payload vs StrategyDefinition.Config (matching DocumentStrategyProvider.ParsePayload).
        const string settingsInPayload = """
            {
              "document": {
                "parameters": [{ "name": "fast", "type": "int", "value": 10 }],
                "nodes": [{ "id": "ema", "type": "ind.ema", "params": { "period": { "$param": "fast" } } }]
              },
              "omsType": "hedging",
              "manageContingentOrders": true,
              "manageGtdExpiry": true,
              "useHyphensInClientOrderIds": false,
              "externalOrderClaims": ["bx-market:v2/OKX/BTC-USDT-SWAP"]
            }
            """;
        const string plainWrapped = """
            {
              "document": {
                "parameters": [{ "name": "fast", "type": "int", "value": 10 }],
                "nodes": [{ "id": "ema", "type": "ind.ema", "params": { "period": { "$param": "fast" } } }]
              }
            }
            """;
        var nodeConfig = new StrategyConfig
        {
            OmsType = OmsType.Hedging,
            ManageContingentOrders = true,
            ManageGtdExpiry = true,
            UseHyphensInClientOrderIds = false,
            ExternalOrderClaims = [Spec.Id],
        };

        string fromPayloadHash = Hash(baseRun with { Strategies = [Strategy(settingsInPayload)] });
        string fromNodeConfigHash = Hash(baseRun with { Strategies = [Strategy(plainWrapped) with { Config = nodeConfig }] });
        string fromBothHash = Hash(baseRun with { Strategies = [Strategy(settingsInPayload) with { Config = nodeConfig }] });

        Assert.Equal(fromPayloadHash, fromNodeConfigHash);
        Assert.Equal(fromPayloadHash, fromBothHash);
        Assert.NotEqual(Hash(baseRun with { Strategies = [Strategy(plainWrapped)] }), fromPayloadHash);
    }
}
