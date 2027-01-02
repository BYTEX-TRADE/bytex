using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Plugins;
using Bytex.Core.Timing;
using Bytex.Core.Trading;
using Bytex.Core.TradingRuntime;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class RuntimeTests
{
    [Fact]
    public void Ema_cross_document_trades_and_is_deterministic()
    {
        StrategyDocument doc = Fixtures.Example("ema-cross");
        (BacktestResult first, DocumentStrategy strategy) = Fixtures.RunBacktest(doc);
        (BacktestResult second, _) = Fixtures.RunBacktest(doc);

        Assert.True(first.TotalOrders > 5, $"expected trades, got {first.TotalOrders} orders");
        Assert.True(first.TotalPositions > 2, $"expected positions, got {first.TotalPositions}");
        Assert.Equal(Fixtures.Fingerprint(first), Fixtures.Fingerprint(second));
        Assert.Contains(strategy.Decisions, d => d.Kind == "order");
        Assert.Contains(strategy.Decisions, d => d.Kind == "condition");
    }

    [Fact]
    public void Breakout_retest_places_protective_orders_and_is_deterministic()
    {
        StrategyDocument doc = Fixtures.Example("breakout-retest");
        (BacktestResult first, DocumentStrategy strategy) = Fixtures.RunBacktest(doc, bars: 4000);
        (BacktestResult second, _) = Fixtures.RunBacktest(doc, bars: 4000);

        Assert.True(first.TotalOrders > 0, "expected at least one entry");
        Assert.Contains(strategy.Decisions, d => d.Kind == "exit" && d.Message.StartsWith("protecting", StringComparison.Ordinal));
        Assert.Contains(strategy.Decisions, d => d.Kind == "transition");
        Assert.Equal(Fixtures.Fingerprint(first), Fixtures.Fingerprint(second));
    }

    [Fact]
    public void Parameter_overrides_change_the_outcome()
    {
        StrategyDocument doc = Fixtures.Example("ema-cross");
        (BacktestResult baseline, _) = Fixtures.RunBacktest(doc);
        (BacktestResult tweaked, _) = Fixtures.RunBacktest(doc, overrides: new Dictionary<string, decimal>(StringComparer.Ordinal) { ["fast"] = 5m, ["slow"] = 60m });

        Assert.NotEqual(Fixtures.Fingerprint(baseline), Fixtures.Fingerprint(tweaked));
    }

    [Fact]
    public void Fired_once_document_stops_after_the_first_position_closes()
    {
        StrategyDocument doc = Fixtures.Example("ema-cross") with { Repeat = new RepeatSettings { Enabled = false } };
        (BacktestResult result, DocumentStrategy strategy) = Fixtures.RunBacktest(doc);

        Assert.Equal("finished", strategy.StopReason);
        Assert.Equal(1, result.TotalPositions);
    }

    [Fact]
    public void Provider_creates_a_strategy_from_a_definition()
    {
        PluginRegistry registry = new();
        registry.AddPlugin(new DocumentsPlugin());
        string json = DocumentJson.Serialize(Fixtures.Example("ema-cross"));
        StrategyDefinition definition = new(DocumentStrategyProvider.ProviderId, "EMA cross", System.Text.Json.JsonDocument.Parse(json).RootElement.Clone(), new StrategyConfig { StrategyId = new StrategyId("Ema-777") });

        Strategy strategy = registry.CreateStrategy(definition);

        DocumentStrategy document = Assert.IsType<DocumentStrategy>(strategy);
        Assert.Equal("Ema-777", document.StrategyId.Value);
        Assert.Equal("EMA cross", document.Document.Name);
    }

    [Fact]
    public void A_position_closed_while_offline_returns_the_document_to_entry_once()
    {
        Dictionary<string, byte[]> saved = new(StringComparer.Ordinal)
        {
            ["document"] = """{"phase":"manage","index":12,"hadPosition":true,"nodes":{"protect":{"managed":"old-001"}}}"""u8.ToArray(),
        };
        DocumentStrategy strategy = Fixtures.RunWithSavedState(Fixtures.Example("breakout-retest"), saved, bars: 4);
        Assert.Equal("entry", strategy.CurrentPhase);
        var transition = Assert.Single(strategy.Decisions, d => d.Kind == "transition");
        Assert.Contains("manage", transition.Message, StringComparison.Ordinal);
        Assert.Equal(false, strategy.LastValues["protect:closed"]);
    }

    [Fact]
    public void Runtime_state_round_trips()
    {
        StrategyDocument doc = Fixtures.Example("breakout-retest");
        (_, DocumentStrategy strategy) = Fixtures.RunBacktest(doc, bars: 1500);
        IDictionary<string, byte[]> state = strategy.Save();
        Assert.True(state.ContainsKey("document"));
        string text = System.Text.Encoding.UTF8.GetString(state["document"]);
        Assert.Contains("\"index\":", text, StringComparison.Ordinal);
        Assert.Contains("\"phase\":", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_strategy_that_fails_to_start_keeps_the_checkpoint_it_was_restored_from()
    {
        // The strategy loads its checkpoint and then cannot start: here the runtime of one of its nodes throws while
        // the plan is built. What a live node writes back to its store for a strategy, on the periodic save and at stop,
        // is what Save() returns, so that has to still be the checkpoint it was given rather than an empty state.
        NodeCatalog catalog = new(NodeCatalog.Default.Types.Select(d => d.Type == "ind.ema"
            ? d with { Factory = _ => throw new InvalidOperationException("the indicator cannot be built") }
            : d));
        byte[] checkpoint = """{"phase":"main","index":42,"hadPosition":true,"nodes":{}}"""u8.ToArray();
        using TradingRuntime runtime = new(new TradingRuntimeConfig { Environment = TradingEnvironment.Live, SaveState = false }, new TestClock());
        runtime.Cache.AddInstrument(Fixtures.BtcUsdt());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = Fixtures.Example("ema-cross"), StrategyId = new StrategyId("Doc-001") }, catalog);
        runtime.ModuleHost.AddStrategy(strategy);
        runtime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["document"] = checkpoint });

        runtime.Start();
        Assert.Equal(ComponentState.Faulted, strategy.State);

        IDictionary<string, byte[]> saved = strategy.Save();

        Assert.True(saved.TryGetValue("document", out byte[]? written), "the restored checkpoint is missing from the saved state");
        Assert.Equal(System.Text.Encoding.UTF8.GetString(checkpoint), System.Text.Encoding.UTF8.GetString(written!));
    }

    [Fact]
    public void A_strategy_whose_document_lost_the_saved_phase_keeps_its_checkpoint()
    {
        // The phase the checkpoint names was renamed in the document, so the start is refused. Putting the document
        // right has to be enough to carry on, which needs the checkpoint to still be there.
        byte[] checkpoint = """{"phase":"renamed-since","index":42,"hadPosition":true,"nodes":{}}"""u8.ToArray();
        using TradingRuntime runtime = new(new TradingRuntimeConfig { Environment = TradingEnvironment.Live, SaveState = false }, new TestClock());
        runtime.Cache.AddInstrument(Fixtures.BtcUsdt());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = Fixtures.Example("ema-cross"), StrategyId = new StrategyId("Doc-001") });
        runtime.ModuleHost.AddStrategy(strategy);
        runtime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["document"] = checkpoint });

        runtime.Start();
        Assert.Equal(ComponentState.Faulted, strategy.State);

        Assert.Equal(System.Text.Encoding.UTF8.GetString(checkpoint), System.Text.Encoding.UTF8.GetString(strategy.Save()["document"]));
    }
}
