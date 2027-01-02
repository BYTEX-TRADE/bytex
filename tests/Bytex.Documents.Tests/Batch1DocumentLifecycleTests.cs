using System.Reflection;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

public sealed class Batch1DocumentLifecycleTests
{
    private static readonly StrategyDocument Template = Fixtures.Example("ema-cross");
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private static NodeDef Node(string id, string type, object? settings = null) =>
        new() { Id = id, Type = type, Params = JsonSerializer.SerializeToElement(settings) };

    private static EdgeDef Edge(string from, string to) => new() { From = from, To = to };

    [Fact]
    public void Issue3514_AI_condition_requires_the_live_opt_in_only_in_live_mode()
    {
        var document = Template with
        {
            Nodes = [.. Template.Nodes, Node("news", "risk.noEntryNear", new { includeAiClassified = true })],
        };
        _ = new DocumentStrategy(new DocumentStrategyConfig { Document = document, Environment = TradingEnvironment.Backtest });
        var error = Assert.Throws<InvalidOperationException>(() =>
            new DocumentStrategy(new DocumentStrategyConfig { Document = document, Environment = TradingEnvironment.Live }));
        Assert.Contains("LIVE_AI_EVENT_CONDITION", error.Message);
    }

    [Fact]
    public void Issue4389_Complete_run_suppresses_later_actions_in_the_same_frame()
    {
        var document = Template with
        {
            Nodes = [Template.Nodes[0], Node("pulse", "flow.timer", new { fireImmediately = true, everyBars = 1 }),
                Node("finish", "flow.completeRun"), Node("later", "act.order", new { sizing = new { mode = "fixed", value = .01m } })],
            Edges = [Edge("pulse:tick", "finish:trigger"), Edge("pulse:tick", "later:trigger")],
        };
        var (result, strategy) = Fixtures.RunBacktest(document, 3);
        Assert.Equal("finished", strategy.StopReason);
        Assert.Empty(result.Orders);
    }

    [Fact]
    public void Complete_run_still_closes_the_position_on_the_same_trigger()
    {
        // The entry fills on the first bar; on the fifth, one trigger both completes the run and closes the position.
        // Whether the close runs must not depend on which of the two nodes the document happens to list first.
        var document = Template with
        {
            Nodes = [Template.Nodes[0], Node("open", "flow.timer", new { fireImmediately = true, everyBars = 1000 }),
                Node("buy", "act.order", new { side = "buy", orderType = "market", sizing = new { mode = "fixed", value = .01m } }),
                Node("end", "flow.timer", new { everyBars = 5 }),
                Node("finish", "flow.completeRun"), Node("flatten", "act.close")],
            Edges = [Edge("open:tick", "buy:trigger"), Edge("end:tick", "finish:trigger"), Edge("end:tick", "flatten:trigger")],
        };
        var (result, strategy) = Fixtures.RunBacktest(document, 10);
        Assert.Equal("finished", strategy.StopReason);
        Assert.Contains(result.Orders, o => o.Side == OrderSide.Buy && o.Status == OrderStatus.Filled);
        Assert.Contains(result.Orders, o => o.Side == OrderSide.Sell && o.Status == OrderStatus.Filled);
    }

    [Fact]
    public void Issue4389_A_tick_before_the_deferred_stop_cannot_start_another_frame()
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "pending-stop" });
        using NodeHarness market = new();
        engine.AddInstrument(market.Market);
        var document = Template with
        {
            Evaluation = EvaluationModes.Quote,
            Nodes = [Template.Nodes[0], Node("pulse", "flow.timer", new { fireImmediately = true, everyBars = 1 }),
                Node("finish", "flow.completeRun"), Node("later", "act.order", new { sizing = new { mode = "fixed", value = .01m } })],
            Edges = [Edge("pulse:tick", "finish:trigger"), Edge("pulse:tick", "later:trigger")],
        };
        var strategy = new DocumentStrategy(new DocumentStrategyConfig { Document = document, WarmupBars = 0 });
        Queue<Action> pending = new();
        var runtime = engine.TradingRuntime;
        strategy.Register(runtime.ModuleHostId, runtime.Clock, runtime.Cache, runtime.MessageBus,
            runtime.Portfolio, runtime.LoggerFactory, pending.Enqueue);
        strategy.Start();
        var bar = market.Candle(1, 100m);
        strategy.HandleBar(bar);
        Assert.True(strategy.IsRunning);
        Assert.Equal("finished", strategy.StopReason);
        var size = market.Market.MakeQuantity(1m);
        strategy.HandleQuoteTick(new QuoteTick(market.Market.Id, bar.Close, bar.Close, size, size, bar.EventTime, bar.EventTime));
        Assert.Equal(0, strategy.TickFrames);
        Assert.Empty(runtime.Cache.Orders(strategyId: strategy.StrategyId));
        Assert.Single(pending)();
        Assert.False(strategy.IsRunning);
    }

    private static void AddCashAccount(BacktestEngine engine)
    {
        var cash = new AccountState(new AccountId("SIM-001"), AccountType.Cash, Currencies.USDT, true,
            [AccountBalance.Of(new Money(1000, Currencies.USDT), Money.Zero(Currencies.USDT))],
            [], new Dictionary<string, string>(), Guid.NewGuid(), default, default);
        engine.TradingRuntime.Cache.AddAccount(new CashAccount(cash));
    }

    private static DocumentStrategy Start(BacktestEngine engine, StrategyDocument document)
    {
        engine.AddInstrument(Fixtures.BtcUsdt());
        var strategy = new DocumentStrategy(new DocumentStrategyConfig { Document = document, WarmupBars = 0 });
        engine.AddStrategy(strategy);
        strategy.Start();
        return strategy;
    }

    // Hold back delivery, as an outstanding history request does. Price handling and restart are real.
    private static void AwaitHistory(DocumentStrategy strategy)
    {
        var requests = (Dictionary<Guid, CandleSeries>)typeof(DocumentStrategy)
            .GetField("_warmupRequests", PrivateInstance)!.GetValue(strategy)!;
        requests.Add(Guid.NewGuid(), Fixtures.MinuteBars(Fixtures.BtcUsdt()));
    }

    private static void FinishHistory(DocumentStrategy strategy) =>
        typeof(DocumentStrategy).GetMethod("FinishWarmup", PrivateInstance)!.Invoke(strategy, null);

    [Fact]
    public void Issue4402_An_account_arriving_during_warmup_is_checked_before_live_replay()
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "late-account" });
        using NodeHarness market = new();
        var strategy = Start(engine, Template with { Account = new AccountSettings { Leverage = 3m } });
        AwaitHistory(strategy);
        strategy.HandleBar(market.Candle(1, 100m));
        AddCashAccount(engine);
        FinishHistory(strategy);
        Assert.False(strategy.IsRunning);
        Assert.Equal(0, strategy.BarFrames);
    }

    [Fact]
    public void Issue5008_Missing_account_cannot_hide_a_later_existing_cash_account()
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "multiple-accounts" });
        using NodeHarness market = new();
        var doc = Template with
        {
            Account = new AccountSettings { Leverage = 3m },
            Instruments = [new InstrumentRef { Ref = "unknown", MarketKey = "bx-market:v2/OTHER/ABC" }, .. Template.Instruments],
        };
        var strategy = Start(engine, doc);
        AddCashAccount(engine);
        strategy.HandleBar(market.Candle(1, 100m));
        Assert.False(strategy.IsRunning);
        Assert.Equal(0, strategy.BarFrames);
    }

    [Fact]
    public void Issue5966_Interrupted_warmup_cannot_deliver_the_previous_runs_live_bar()
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "interrupted" });
        using NodeHarness market = new();
        var strategy = Start(engine, Template);
        AwaitHistory(strategy);
        strategy.HandleBar(market.Candle(1, 91m));
        strategy.Stop();
        strategy.Start();
        AwaitHistory(strategy);
        strategy.HandleBar(market.Candle(2, 102m));
        FinishHistory(strategy);
        Assert.Equal(1, strategy.BarFrames);
        Assert.Equal(102m, strategy.LastValues["bars:close"]);
    }
}
