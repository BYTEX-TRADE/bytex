using System.Reflection;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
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

    [Fact]
    public void A_stopped_strategy_started_again_goes_on_managing_its_position()
    {
        // Stopping leaves orders and positions as they are, so the instance that is started again has to be the one
        // that was stopped: here its time stop still counts from the entry it made before.
        const string Held = """
            {
              "schemaVersion": "2.0",
              "id": "held-over-a-stop",
              "name": "Buy once and leave after six bars",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "start", "type": "flow.timer", "params": { "everyBars": 100, "fireImmediately": true } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "onlyWhenFlat": true, "sizing": { "mode": "fixed", "value": "0.05" } } },
                { "id": "protect", "type": "risk.exit", "params": { "stop": { "anchor": "percent", "offset": { "value": "40" } }, "timeStopBars": 6 } }
              ],
              "edges": [
                { "from": "start:tick", "to": "buy:trigger" },
                { "from": "buy:position", "to": "protect:position" }
              ]
            }
            """;
        StrategyDocument d = DocumentJson.Deserialize(Held);
        IReadOnlyList<Bar> bars = Fixtures.RandomWalkBars(Fixtures.BtcUsdt(), Fixtures.MinuteBars(Fixtures.BtcUsdt()), 20);
        using BacktestEngine engine = Engine();
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = d });
        engine.AddStrategy(strategy);
        engine.AddData(bars.Take(3).Cast<IData>());
        engine.Run(streaming: true);
        Assert.Single(engine.TradingRuntime.Cache.PositionsOpen());

        strategy.Stop();
        strategy.Start();
        engine.AddData(bars.Skip(3).Cast<IData>());
        engine.Run(streaming: true);

        Assert.Empty(engine.TradingRuntime.Cache.PositionsOpen());
        Assert.Empty(engine.TradingRuntime.Cache.OrdersOpen());
        engine.End();
    }

    [Fact]
    public void A_stopped_strategy_left_holding_nothing_starts_again_from_the_initial_phase()
    {
        // Its bracket is stopped out while it is stopped, where it cannot see it. Keeping the managing phase would leave
        // it waiting for a close that has already happened.
        const string Managed = """
            {
              "schemaVersion": "2.0",
              "id": "stopped-out-over-a-stop",
              "name": "Buy, then manage until out",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "phases": [ { "id": "entry", "initial": true, "nodes": [ "start" ] }, { "id": "manage" } ],
              "transitions": [
                { "from": "entry", "to": "manage", "on": "buy:filled" },
                { "from": "manage", "to": "entry", "on": "buy:closed" }
              ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "start", "type": "flow.timer", "params": { "everyBars": 100, "fireImmediately": true } },
                { "id": "stop", "type": "level.pinned", "params": { "price": "45000" } },
                { "id": "target", "type": "level.pinned", "params": { "price": "60000" } },
                { "id": "buy", "type": "act.bracket", "params": { "side": "buy", "sizing": { "mode": "fixed", "value": "0.05" } } }
              ],
              "edges": [
                { "from": "start:tick", "to": "buy:trigger" },
                { "from": "stop:price", "to": "buy:stop" },
                { "from": "target:price", "to": "buy:target" }
              ]
            }
            """;
        Instrument instrument = Fixtures.BtcUsdt();
        Bar Flat(int minute, decimal price)
        {
            UnixNanos time = UnixNanos.FromSeconds(60L * minute);
            Price at = instrument.MakePrice(price);
            return new Bar(Fixtures.MinuteBars(instrument), at, at, at, at, instrument.MakeQuantity(10m), time, time);
        }

        using BacktestEngine engine = Engine();
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = DocumentJson.Deserialize(Managed) });
        engine.AddStrategy(strategy);
        engine.AddData(new IData[] { Flat(1, 50_000m), Flat(2, 50_000m) });
        engine.Run(streaming: true);
        Assert.Equal("manage", strategy.CurrentPhase);

        strategy.Stop();
        engine.AddData(new IData[] { Flat(3, 40_000m), Flat(4, 50_000m) });
        engine.Run(streaming: true);
        Assert.Empty(engine.TradingRuntime.Cache.PositionsOpen());

        strategy.Start();
        engine.AddData(new IData[] { Flat(5, 50_000m), Flat(6, 50_000m) });
        engine.Run(streaming: true);

        Assert.Equal("manage", strategy.CurrentPhase);
        Assert.Single(engine.TradingRuntime.Cache.PositionsOpen());
        engine.End();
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
