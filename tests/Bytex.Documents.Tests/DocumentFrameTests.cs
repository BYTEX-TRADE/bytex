using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.TradingRuntime;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

public partial class DocumentFrameTests
{
    private static readonly StrategyDocument Sample = Fixtures.Example("ema-cross");

    private static NodeDef Node(string id, string type, object? settings = null) =>
        new() { Id = id, Type = type, Params = settings is null ? null : JsonSerializer.SerializeToElement(settings) };

    private static EdgeDef Wire(string from, string to) => new() { From = from, To = to };

    private static NodeDef Entry => Node("buy", "act.order", new
    {
        side = "buy", orderType = "market", sizing = new { mode = "fixed", value = 0.1m }, onlyWhenFlat = false,
    });

    private static StrategyDocument Document(NodeDef[] nodes, EdgeDef[] edges) => Sample with
    {
        Nodes = [Sample.Nodes[0], .. nodes, Entry],
        Edges = edges,
    };

    private static BacktestEngine Engine()
    {
        BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "frames",
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Backtest, LoadState = true, SaveState = false },
        });
        engine.AddInstrument(Fixtures.BtcUsdt());
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        return engine;
    }

    private static (BacktestResult Result, DocumentStrategy Strategy) Run(StrategyDocument document, IEnumerable<IData> data,
        IReadOnlyList<Bar>? history = null, IDictionary<string, byte[]>? saved = null)
    {
        using BacktestEngine engine = Engine();
        engine.AddData(data);
        DocumentStrategy strategy = new(new DocumentStrategyConfig
        {
            Document = document, StrategyId = new StrategyId("Doc-001"), WarmupHistory = history,
        });
        engine.AddStrategy(strategy);
        if (saved is not null)
        {
            engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, saved);
        }

        engine.Run();
        return (engine.GetResult(), strategy);
    }

    private static StrategyDocument Pulses() => Document(
        [Node("clock", "flow.timer", new { everyBars = 1, fireImmediately = true }), Node("n", "flow.counter")],
        [Wire("clock:tick", "n:increment"), Wire("clock:tick", "buy:trigger")]);

    [Fact]
    public void Consecutive_pulses_reach_both_actions_and_counters()
    {
        (BacktestResult result, DocumentStrategy strategy) = Fixtures.RunBacktest(Pulses(), 5);
        Assert.Equal(5m, strategy.LastValues["n:count"]);
        Assert.Equal(5, result.Fills.Count);
    }

    [Fact]
    public void A_sustained_condition_has_only_one_edge()
    {
        StrategyDocument d = Document([Node("condition", "cond.compare", new { op = "gt", value = 0 }), Node("n", "flow.counter")],
            [Wire("bars:close", "condition:a"), Wire("condition:out", "n:increment"), Wire("condition:out", "buy:trigger")]);
        var (result, strategy) = Fixtures.RunBacktest(d, 5);
        Assert.Equal(1m, strategy.LastValues["n:count"]);
        Assert.Single(result.Fills);
    }

    [Fact]
    public void Shared_nodes_belong_to_every_declared_phase()
    {
        StrategyDocument d = Pulses() with
        {
            Phases = [new PhaseDef { Id = "entry", Initial = true, Nodes = ["clock"] },
                new PhaseDef { Id = "again", Nodes = ["clock"] }, new PhaseDef { Id = "done" }],
            Transitions = [new TransitionDef { From = "entry", To = "again", On = "clock:tick" },
                new TransitionDef { From = "again", To = "done", On = "clock:tick" }],
        };
        var (result, strategy) = Fixtures.RunBacktest(d, 4);
        Assert.Equal("done", strategy.CurrentPhase);
        Assert.Equal(2, result.Fills.Count);
    }

    [Fact]
    public void Inactive_actions_rearm_when_their_phase_returns()
    {
        using NodeHarness h = new();
        StrategyDocument d = Document([Node("up", "cond.compare", new { op = "gt", value = 100 }),
            Node("down", "cond.compare", new { op = "lt", value = 100 }), Node("exit", "act.close")],
            [Wire("bars:close", "up:a"), Wire("bars:close", "down:a"), Wire("up:out", "buy:trigger"), Wire("down:out", "exit:trigger")])
            with
            {
                Phases = [new PhaseDef { Id = "entry", Initial = true, Nodes = ["buy"] }, new PhaseDef { Id = "manage", Nodes = ["exit"] }],
                Transitions = [new TransitionDef { From = "entry", To = "manage", On = "up:out" },
                    new TransitionDef { From = "manage", To = "entry", On = "down:out" }],
            };
        var (result, _) = Run(d, [h.Candle(1, 105m), h.Candle(2, 95m), h.Candle(3, 105m), h.Candle(4, 95m)]);
        Assert.Equal(4, result.Fills.Count);
    }

    [Fact]
    public void Historical_conditions_do_not_transition_live_phases()
    {
        using NodeHarness h = new();
        StrategyDocument d = Document([Node("above", "cond.compare", new { op = "gt", value = 100 }), Node("avg", "ind.ema")],
            [Wire("bars:bars", "avg:bars"), Wire("bars:close", "above:a"), Wire("above:out", "buy:trigger")]) with
        {
            Phases = [new PhaseDef { Id = "entry", Initial = true, Nodes = ["buy"] }, new PhaseDef { Id = "manage" }],
            Transitions = [new TransitionDef { From = "entry", To = "manage", On = "above:out" }],
        };
        var (_, strategy) = Run(d, [h.Candle(3, 99m)], [h.Candle(1, 120m), h.Candle(2, 110m)]);
        Assert.Equal(2, strategy.Warmup[0].FromHistory);
        Assert.Equal("entry", strategy.CurrentPhase);
    }

    [Fact]
    public void Revision_never_consumes_the_final_close()
    {
        using NodeHarness h = new();
        var (_, strategy) = Run(Sample, [h.Candle(1, 95m) with { IsRevision = true }, h.Candle(1, 120m)]);
        Assert.Equal(1, strategy.BarFrames);
        Assert.Equal(120m, strategy.LastValues["bars:close"]);
    }

    [Fact]
    public void A_strict_engulfing_pair_reaches_the_backtest_action()
    {
        using NodeHarness h = new();
        StrategyDocument d = Document([Node("body", "cond.pattern.engulfing")],
            [Wire("bars:bars", "body:bars"), Wire("body:out", "buy:trigger")]);
        var (result, strategy) = Run(d, [h.Candle(1, 99m, open: 100m), h.Candle(2, 101m, open: 98m)]);
        Assert.Equal(true, strategy.LastValues["body:out"]);
        Assert.Single(result.Fills);
    }

    [Theory]
    [InlineData("ind.vwap")]
    [InlineData("ind.ema")]
    public void An_explicit_indicator_price_must_match_its_connected_series(string type)
    {
        StrategyDocument d = Sample with
        {
            Nodes = Sample.Nodes.Select(n => n.Id != "fast" ? n : Node("fast", type, new { priceType = "bid" })).ToList(),
        };
        Assert.Contains(new DocumentValidator().Validate(d).Blocks, b => b.NodeId == "fast" && b.Code == Codes.ParamInvalid);
        d = d with { CandleSeriesDefinitions = [d.CandleSeriesDefinitions[0] with { PriceType = "bid" }] };
        Assert.True(new DocumentValidator().Validate(d).IsValid);
    }

    private static StrategyDocument Rolling() => Document(
        [Node("positive", "cond.compare", new { op = "gt", value = 0 }), Node("hold", "cond.holdFor", new { bars = 3 }),
            Node("z", "ind.zscore", new { period = 3 }), Node("slope", "ind.slope", new { lookback = 2 }),
            Node("timer", "flow.timer", new { everyBars = 8 }),
            Node("div", "cond.pattern.divergence", new { lookback = 3 })],
        [Wire("bars:close", "positive:a"), Wire("positive:out", "hold:in"), Wire("bars:close", "z:value"),
            Wire("bars:close", "slope:value"), Wire("timer:tick", "buy:trigger"),
            Wire("bars:close", "div:price"), Wire("bars:open", "div:oscillator")]);

    [Fact]
    public void Tick_frames_do_not_move_rolling_windows()
    {
        var (_, strategy) = Fixtures.RunWithTicks(Rolling() with { Evaluation = EvaluationModes.Either }, 2);
        Assert.True(strategy.TickFrames > 0);
        Assert.Equal(2m, strategy.LastValues["hold:count"]);
        Assert.Equal(2m, strategy.LastValues["timer:count"]);
        Assert.Equal(false, strategy.LastValues["slope:ready"]);
        Assert.Equal(false, strategy.LastValues["z:ready"]);
    }

    [Theory]
    [InlineData(8, 1)]
    [InlineData(15, 3)]
    public void Slower_series_advances_windows_once_per_new_source_close(int minutes, int expected)
    {
        using NodeHarness h = new();
        StrategyDocument d = Rolling();
        d = d with
        {
            CandleSeriesDefinitions = [Sample.CandleSeriesDefinitions[0], Sample.CandleSeriesDefinitions[0] with { Ref = "slow", Step = 5 }],
            Nodes = d.Nodes.Select(n => n.Id == "bars" ? Node("bars", "data.bars", new { candleSeries = "slow" }) : n).ToList(),
        };
        var series = DocumentValidator.ToCandleSeries(d.CandleSeriesDefinitions[1], h.Market.Id);
        List<IData> input = [];
        for (int i = 1; i <= minutes; i++)
        {
            if (i % 5 == 0)
            {
                input.Add(h.Candle(i, 90m + 2m * i) with { CandleSeries = series });
            }

            input.Add(h.Candle(i, 200m));
        }

        DocumentStrategy strategy = Run(d, input).Strategy;
        Assert.Equal((decimal)expected, strategy.LastValues["hold:count"]);
        Assert.Equal(expected == 3, strategy.LastValues["z:ready"]);
        Assert.Equal(expected == 3, strategy.LastValues["slope:ready"]);
        if (expected == 3)
        {
            Assert.Equal(10m, strategy.LastValues["slope:value"]);
        }
    }

    [Fact]
    public void Restored_history_provides_the_last_close_for_the_first_trade()
    {
        using NodeHarness h = new();
        Bar previous = h.Candle(2, 105m);
        UnixNanos time = UnixNanos.FromSeconds(150);
        TradeTick tick = new(h.Market.Id, h.Market.MakePrice(99m), h.Market.MakeQuantity(1), AggressorSide.Buyer, new TradeId("T"), time, time);
        Dictionary<string, byte[]> saved = new() { ["document"] = JsonSerializer.SerializeToUtf8Bytes(new { index = 20 }) };
        DocumentStrategy strategy = Run(Sample with { Evaluation = EvaluationModes.Trade }, [tick], [previous], saved).Strategy;
        Assert.Equal(1, strategy.TickFrames);
        Assert.Equal(20, strategy.BarIndex);
    }

    /// <summary>A document whose first market trades near 2,000 and which buys a second one near 50,000.</summary>
    private const string TwoMarkets = """
        {
          "schemaVersion": "2.0",
          "id": "size-the-second-market",
          "name": "Buy the second market",
          "instruments": [
            { "ref": "primary", "marketKey": "bx-market:v2/SIM/ETHUSDT" },
            { "ref": "second", "marketKey": "bx-market:v2/SIM/BTCUSDT" }
          ],
          "candleSeriesDefinitions": [
            { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" },
            { "ref": "other", "instrument": "second", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" }
          ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "btc", "type": "data.bars", "params": { "candleSeries": "other" } },
            { "id": "zero", "type": "level.pinned", "params": { "price": 1 } },
            { "id": "up", "type": "cond.compare", "params": { "op": "gt" } },
            { "id": "size", "type": "risk.sizing", "params": { "sizing": { "mode": "notional", "value": "1000" } } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "onlyWhenFlat": true } }
          ],
          "edges": [
            { "from": "btc:close", "to": "up:a" },
            { "from": "zero:price", "to": "up:b" },
            { "from": "up:out", "to": "buy:trigger" },
            { "from": "size:quantity", "to": "buy:quantity" }
          ]
        }
        """;

    private static CurrencyPair EthUsdt(Quantity? minQuantity = null) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("ETHUSDT"), Fixtures.Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.ETH,
        PricePrecision = 2,
        SizePrecision = 6,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.000001m, 6),
        MinQuantity = minQuantity,
    });

    private sealed class BothMarkets : IValidationContext
    {
        private readonly Instrument[] _instruments = [Fixtures.BtcUsdt(), EthUsdt(new Quantity(0.1m, 6))];

        public TradingEnvironment TargetEnvironment => TradingEnvironment.Backtest;

        public bool ProvidesInstruments => true;

        public Instrument? Instrument(MarketKey id) => _instruments.FirstOrDefault(i => i.Id == id);

        public (UnixNanos Start, UnixNanos End)? DataRange(CandleSeries candleSeries) => null;
    }

    [Fact]
    public void A_position_size_is_held_to_the_minimum_of_the_market_it_sizes()
    {
        // 0.02 is an order the second market takes and the first does not.
        StrategyDocument d = DocumentJson.Deserialize(TwoMarkets.Replace("""{ "mode": "notional", "value": "1000" }""", """{ "mode": "fixed", "value": "0.02" }""", StringComparison.Ordinal));

        ValidationReport report = new DocumentValidator().Validate(d, new BothMarkets());

        Assert.DoesNotContain(report.Findings, f => f.Code == Codes.MinQuantity);
    }

    [Theory]
    [InlineData("direct", "0.02")]
    [InlineData("throughMath", "0.01")]
    [InlineData("alsoWatched", "0.02")]
    public void A_position_size_with_nothing_wired_into_it_is_computed_for_the_market_that_takes_it(string wiring, string expected)
    {
        // The document's first market trades near 2,000 and the one it buys near 50,000. 1,000 USDT of the second is
        // 0.02 of it; priced at the first market it would be 0.5, twenty-five times what was asked for.
        CurrencyPair btc = Fixtures.BtcUsdt();
        CurrencyPair eth = EthUsdt();
        string json = wiring switch
        {
            // Halved on the way to the order.
            "throughMath" => TwoMarkets
                .Replace("""{ "from": "size:quantity", "to": "buy:quantity" }""", """{ "from": "size:quantity", "to": "half:a" }, { "from": "half:value", "to": "buy:quantity" }""", StringComparison.Ordinal)
                .Replace("""{ "id": "buy",""", """{ "id": "half", "type": "ind.math", "params": { "op": "multiply", "value": "0.5" } }, { "id": "buy",""", StringComparison.Ordinal),
            // Something else reads the figure as well, which takes nothing with it.
            "alsoWatched" => TwoMarkets
                .Replace("""{ "from": "size:quantity", "to": "buy:quantity" }""", """{ "from": "size:quantity", "to": "buy:quantity" }, { "from": "size:quantity", "to": "some:a" }, { "from": "zero:price", "to": "some:b" }""", StringComparison.Ordinal)
                .Replace("""{ "id": "buy",""", """{ "id": "some", "type": "cond.compare", "params": { "op": "gt" } }, { "id": "buy",""", StringComparison.Ordinal),
            _ => TwoMarkets,
        };
        StrategyDocument d = DocumentJson.Deserialize(json);
        Bar Flat(CurrencyPair instrument, int minute, decimal price)
        {
            UnixNanos time = UnixNanos.FromSeconds(60L * minute);
            Price at = instrument.MakePrice(price);
            return new Bar(Fixtures.MinuteBars(instrument), at, at, at, at, instrument.MakeQuantity(10m), time, time);
        }

        using BacktestEngine engine = Engine();
        engine.AddInstrument(eth);
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = d });
        engine.AddStrategy(strategy);
        engine.AddData(new IData[] { Flat(btc, 1, 50_000m), Flat(eth, 1, 2_000m), Flat(btc, 2, 50_000m), Flat(eth, 2, 2_000m) });
        engine.Run();

        Order order = Assert.Single(engine.TradingRuntime.Cache.Orders());
        Assert.Equal(btc.Id, order.MarketKey);
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), order.Quantity.Value);
    }

    [Fact]
    public void Primary_is_evaluated_after_a_buffered_secondary_at_the_same_close()
    {
        using NodeHarness h = new();
        StrategyDocument d = Sample with
        {
            CandleSeriesDefinitions = [Sample.CandleSeriesDefinitions[0], Sample.CandleSeriesDefinitions[0] with { Ref = "other", Step = 5 }],
            Nodes = [.. Sample.Nodes, Node("otherBars", "data.bars", new { candleSeries = "other" })],
        };
        using BacktestEngine engine = Engine();
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = d });
        engine.AddStrategy(strategy);
        strategy.Start();
        try
        {
            const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
            List<Bar> held = (List<Bar>)typeof(DocumentStrategy).GetField("_heldBack", Flags)!.GetValue(strategy)!;
            held.Add(h.Candle(5, 95m));
            held.Add(h.Candle(5, 115m) with { CandleSeries = DocumentValidator.ToCandleSeries(d.CandleSeriesDefinitions[1], h.Market.Id) });
            typeof(DocumentStrategy).GetMethod("FinishWarmup", Flags)!.Invoke(strategy, null);
            Assert.Equal(115m, strategy.LastValues["otherBars:close"]);
        }
        finally
        {
            strategy.Stop();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Restart_uses_the_loaded_plan_state(bool reset)
    {
        using BacktestEngine engine = Engine();
        StrategyDocument d = Sample with
        {
            Phases = [new PhaseDef { Id = "entry", Initial = true }, new PhaseDef { Id = "manage" }],
        };
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = d });
        engine.AddStrategy(strategy);
        strategy.Start();
        strategy.Stop();
        if (reset)
        {
            strategy.Reset();
            Assert.Null(strategy.Plan);
        }

        engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId,
            new Dictionary<string, byte[]> { ["document"] = JsonSerializer.SerializeToUtf8Bytes(new { phase = "manage", index = 42 }) });
        strategy.Load();
        strategy.Start();
        try
        {
            Assert.Equal("manage", strategy.CurrentPhase);
            Assert.Equal(42, strategy.BarIndex);
        }
        finally
        {
            strategy.Stop();
        }
    }
}
