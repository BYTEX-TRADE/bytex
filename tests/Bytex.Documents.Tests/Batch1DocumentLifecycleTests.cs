using System.Reflection;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Timing;
using Bytex.Core.TradingRuntime;
using Bytex.Documents.Catalog;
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

    [Fact]
    public void Omitted_config_environment_follows_the_live_rules_of_the_host()
    {
        var document = Template with
        {
            Nodes = [.. Template.Nodes, Node("news", "risk.noEntryNear", new { includeAiClassified = true })],
        };

        // Constructing with Config.Environment == null succeeds because the host environment is not known yet.
        var strategy = new DocumentStrategy(new DocumentStrategyConfig { Document = document, WarmupBars = 0 });

        using TradingRuntime liveRuntime = new(
            new TradingRuntimeConfig { Environment = TradingEnvironment.Live },
            new TestClock());

        var error = Assert.Throws<InvalidOperationException>(() => liveRuntime.ModuleHost.AddStrategy(strategy));
        Assert.Contains("LIVE_AI_EVENT_CONDITION", error.Message);
        Assert.Empty(liveRuntime.ModuleHost.Strategies);

        // Positive control: the same document starts cleanly on a Sandbox runtime or with the Live opt-in.
        var sandboxStrategy = new DocumentStrategy(new DocumentStrategyConfig { Document = document, WarmupBars = 0 });
        using TradingRuntime sandboxRuntime = new(
            new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox },
            new TestClock());
        sandboxRuntime.ModuleHost.AddStrategy(sandboxStrategy);
        sandboxStrategy.Start();
        Assert.True(sandboxStrategy.IsRunning);

        var optedIn = document with
        {
            Modes = new ModeSettings { Live = new LiveModeSettings { AllowAiAnnotationConditions = true } },
        };
        var liveOptInStrategy = new DocumentStrategy(new DocumentStrategyConfig { Document = optedIn, WarmupBars = 0 });
        using TradingRuntime liveOptInRuntime = new(
            new TradingRuntimeConfig { Environment = TradingEnvironment.Live },
            new TestClock());
        liveOptInRuntime.ModuleHost.AddStrategy(liveOptInStrategy);
        liveOptInStrategy.Start();
        Assert.True(liveOptInStrategy.IsRunning);
    }

    [Fact]
    public void Omitted_config_environment_refuses_a_lab_only_node_on_sandbox_and_live_hosts()
    {
        NodeTypeDescriptor labOnly = new()
        {
            Type = "custom.labOnly",
            Kind = NodeKind.Condition,
            DisplayName = "Lab only",
            Description = "Allowed only in backtest.",
            FaceTemplate = "Lab only",
            Outputs = [new PortSpec("out", ValueKind.Bool)],
            Modes = NodeModes.Lab,
            Factory = _ => new NoopEvaluator(),
        };
        NodeCatalog catalog = new(NodeCatalog.Default.Types);
        catalog.Register(labOnly);

        var document = Template with
        {
            Nodes = [.. Template.Nodes, new NodeDef { Id = "lab", Type = "custom.labOnly" }],
        };

        foreach (TradingEnvironment env in new[] { TradingEnvironment.Sandbox, TradingEnvironment.Live })
        {
            var strategy = new DocumentStrategy(new DocumentStrategyConfig { Document = document, WarmupBars = 0 }, catalog);
            using TradingRuntime runtime = new(new TradingRuntimeConfig { Environment = env }, new TestClock());

            var error = Assert.Throws<InvalidOperationException>(() => runtime.ModuleHost.AddStrategy(strategy));
            Assert.Contains("NODE_MODE_NOT_ALLOWED", error.Message);
            Assert.Empty(runtime.ModuleHost.Strategies);
        }
    }

    private sealed class NoopEvaluator : INodeEvaluator
    {
        public void Evaluate(EvalContext context) => context.Set("out", false);
    }
}
