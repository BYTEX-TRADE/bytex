using System.Reflection;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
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

    private sealed class OpenTimeHistory(TradingRuntimeServices services, IReadOnlyList<Bar> bars)
        : DataClientBase(new ClientId("OpenTimeHistory"), Fixtures.Sim, services)
    {
        public override Task RequestAsync(RequestCommand command, CancellationToken ct)
        {
            var request = Assert.IsType<RequestBars>(command);
            SendResponse(request, typeof(Bar), bars.Where(b => b.CandleSeries == request.CandleSeries &&
                b.EventTime.AddNanos(-b.CandleSeries.Spec.IntervalNanos) <= request.End).Cast<IData>().ToList());
            return Task.CompletedTask;
        }
    }

    private static DocumentStrategy StartWithHistory(BacktestEngine engine, StrategyDocument doc, IReadOnlyList<Bar> bars)
    {
        var history = new OpenTimeHistory(engine.TradingRuntime.Services, bars);
        engine.TradingRuntime.AddDataClient(history);
        engine.TradingRuntime.MarketDataService.RegisterVenueRouting(Fixtures.Sim, history);
        DocumentStrategy strategy = new(new DocumentStrategyConfig
        {
            Document = doc, Environment = TradingEnvironment.Sandbox, WarmupBars = 1,
        });
        engine.AddStrategy(strategy);
        return strategy;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    public void Secondary_close_starting_warmup_leaves_the_simultaneous_primary_signal_live(int deliveryLagMs)
    {
        using NodeHarness h = new();
        using BacktestEngine engine = Engine();
        var doc = Document([Node("up", "cond.compare", new { op = "gt", value = 100 })],
            [Wire("bars:close", "up:a"), Wire("up:out", "buy:trigger")]) with
        {
            CandleSeriesDefinitions = [Sample.CandleSeriesDefinitions[0],
                Sample.CandleSeriesDefinitions[0] with { Ref = "slow", Step = 5 }],
        };
        Bar primary = h.Candle(5, 105m) with { CreatedTime = UnixNanos.FromMilliseconds(300_000 + deliveryLagMs) };
        Bar slow = primary with { CandleSeries = DocumentValidator.ToCandleSeries(doc.CandleSeriesDefinitions[1], h.Market.Id) };
        var strategy = StartWithHistory(engine, doc, [h.Candle(4, 95m), primary, slow]);
        engine.AddData([slow, primary]);
        engine.Run();

        Assert.Empty(engine.GetResult().FaultedStrategies);
        Assert.Single(engine.GetResult().Fills);
        var progress = Assert.Single(strategy.Warmup, w => w.CandleSeries == primary.CandleSeries);
        Assert.Equal(1, progress.FromHistory);
        Assert.Equal(2, progress.Received);
    }

    [Theory]
    [InlineData(300)] // 12:00, a previous primary close.
    [InlineData(30)]  // 12:04:30, between primary closes.
    public void A_late_secondary_bar_does_not_cut_off_newer_primary_history(int secondsLate)
    {
        using NodeHarness h = new();
        using BacktestEngine engine = Engine();
        var other = Sample.CandleSeriesDefinitions[0] with { Ref = "other", Aggregation = "second", Step = secondsLate };
        var doc = Sample with { CandleSeriesDefinitions = [Sample.CandleSeriesDefinitions[0], other] };
        Bar latest = h.Candle(725, 105m);
        Bar secondary = latest with
        {
            CandleSeries = DocumentValidator.ToCandleSeries(other, h.Market.Id),
            EventTime = latest.EventTime.AddNanos(-secondsLate * UnixNanos.NanosPerSecond),
        };
        Bar[] primary = [h.Candle(723, 103m), h.Candle(724, 104m), latest];
        var strategy = StartWithHistory(engine, doc, primary);
        engine.AddData([secondary]);
        engine.Run();

        Assert.Empty(engine.GetResult().FaultedStrategies);
        Assert.Equal(primary.Select(b => b.EventTime.Value), strategy.WarmupValues.Select(p => p.BarTs));
        var progress = Assert.Single(strategy.Warmup, w => w.CandleSeries == latest.CandleSeries);
        Assert.Equal(3, progress.FromHistory);
        Assert.Equal(latest.EventTime, progress.Last);
    }

    [Fact]
    public void Timer_warmup_includes_the_last_closed_primary_bar_before_any_live_bar()
    {
        using NodeHarness h = new();
        using BacktestEngine engine = Engine();
        Bar latest = h.Candle(725, 105m);
        var strategy = StartWithHistory(engine, Sample, [h.Candle(724, 104m), latest]);
        UnixNanos time = latest.EventTime.AddNanos(2 * UnixNanos.NanosPerSecond);
        engine.AddData([new TradeTick(h.Market.Id, latest.Close, latest.Volume, AggressorSide.Buyer, new TradeId("T"), time, time)]);
        engine.Run(start: latest.EventTime);

        Assert.Empty(engine.GetResult().FaultedStrategies);
        var progress = Assert.Single(strategy.Warmup);
        Assert.Equal(2, progress.FromHistory);
        Assert.Equal(progress.FromHistory, progress.Received);
        Assert.Equal(latest.EventTime, progress.Last);
        Assert.Empty(engine.GetResult().Fills);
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
