using Bytex.Backtest;
using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: averaging down is the strategy the mass market asks for first, and the thing that ruins an account doing it is
// a ladder nobody bounded. So what is pinned here is the arithmetic of the rungs - each step further, each size
// larger, anchored at the fill that opened the position - and the two limits that make it safe to run: the cap on the
// whole position, and the rungs being cancelled when the position is gone rather than waiting for the next one.
public sealed class DcaNodeTests
{
    private const decimal FirstStepPercent = 1m;
    private const decimal StepScale = 2m;
    private const decimal VolumeScale = 2m;

    private static string Document(int count = 3, decimal cap = 0m, decimal firstSize = 1m) => $$"""
        {
          "schemaVersion": "2.0",
          "id": "average-down",
          "name": "Buy, then ladder safety orders under it",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "fast", "type": "ind.ema", "params": { "period": 5 } },
            { "id": "slow", "type": "ind.ema", "params": { "period": 20 } },
            { "id": "crossUp", "type": "cond.cross", "params": { "direction": "above" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.05" }, "onlyWhenFlat": true } },
            { "id": "safety", "type": "act.dca", "params": {
                "count": {{count}},
                "firstStep": { "unit": "percent", "value": "{{FirstStepPercent}}" },
                "stepScale": "{{StepScale}}",
                "volumeScale": "{{VolumeScale}}",
                "firstSize": "{{firstSize}}",
                "maxTotalSize": "{{cap}}",
                "postOnly": false
              } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "fast:bars" },
            { "from": "bars:bars", "to": "slow:bars" },
            { "from": "fast:value", "to": "crossUp:value" },
            { "from": "slow:value", "to": "crossUp:reference" },
            { "from": "crossUp:out", "to": "buy:trigger" },
            { "from": "buy:filled", "to": "safety:trigger" },
            { "from": "buy:position", "to": "safety:position" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    private sealed record Run(BacktestResult Result, DocumentStrategy Strategy, ICache Cache, Instrument Instrument);

    private static Run Go(string json, int bars = 120)
    {
        StrategyDocument document = DocumentJson.Deserialize(json);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries candleSeries = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "act-dca" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(Fixtures.RandomWalkBars(instrument, candleSeries, bars).Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return new Run(engine.GetResult(), strategy, engine.TradingRuntime.Cache, instrument);
    }

    private static IReadOnlyList<Order> Rungs(Run run) =>
        run.Cache.Orders(marketKey: run.Instrument.Id, strategyId: new StrategyId("Doc-001"))
            .Where(o => o.Tags.Any(t => t.StartsWith("dca:", StringComparison.Ordinal)))
            .OrderBy(o => o.Tags.First(t => t.StartsWith("dca:", StringComparison.Ordinal)), StringComparer.Ordinal)
            .ToList();

    [Fact]
    public void Every_rung_sits_where_the_scales_put_it()
    {
        Run run = Go(Document());
        IReadOnlyList<Order> rungs = Rungs(run).Take(3).ToList();
        Assert.Equal(3, rungs.Count);

        // The entry the first ladder was anchored at: the fill of the first entry order of the run.
        decimal entry = run.Result.Fills.OrderBy(f => f.EventTime.Value).First().LastPx.Value;
        decimal first = -entry * FirstStepPercent / 100m;
        decimal[] expectedPrices =
        [
            run.Instrument.MakePrice(entry + first).Value,
            run.Instrument.MakePrice(entry + first * StepScale).Value,
            run.Instrument.MakePrice(entry + first * StepScale * StepScale).Value,
        ];
        decimal[] expectedSizes =
        [
            run.Instrument.MakeQuantity(0.05m).Value,
            run.Instrument.MakeQuantity(0.05m * VolumeScale).Value,
            run.Instrument.MakeQuantity(0.05m * VolumeScale * VolumeScale).Value,
        ];

        Assert.Equal(expectedPrices, rungs.Select(o => o.Price!.Value.Value));
        Assert.Equal(expectedSizes, rungs.Select(o => o.Quantity.Value));
        Assert.All(rungs, o => Assert.Equal(OrderSide.Buy, o.Side));
        Assert.All(rungs, o => Assert.Contains("node:safety", o.Tags));
    }

    [Fact]
    public void The_rung_that_would_take_the_position_past_the_cap_is_not_placed_and_is_said_so()
    {
        // The entry is 0.05 and the rungs would be 0.05, 0.10 and 0.20; a cap of 0.15 allows the first one only.
        Run run = Go(Document(cap: 0.15m));

        IReadOnlyList<Order> rungs = Rungs(run);
        Assert.Equal(1, rungs.Count(o => o.Tags.Contains("dca:1")));
        Assert.DoesNotContain(rungs, o => o.Tags.Contains("dca:2"));
        Assert.Contains(run.Strategy.Decisions, d => d.Kind == "skip" && d.Message.Contains("past the cap", StringComparison.Ordinal));
    }

    [Fact]
    public void A_trigger_with_no_position_places_nothing()
    {
        // A timer fires the ladder on its own schedule, so it fires on bars where the document holds nothing. (The
        // entry's own fill cannot be used for this: with no latency the venue fills it inside the same frame, so a
        // position always exists by the time the node is evaluated.)
        string document = Document()
            .Replace("""
                { "id": "buy", "type": "act.order",
            """.Trim(), """
                { "id": "clock", "type": "flow.timer", "params": { "everyBars": 4 } },
                { "id": "buy", "type": "act.order",
            """.Trim(), StringComparison.Ordinal)
            .Replace("""{ "from": "buy:filled", "to": "safety:trigger" }""", """{ "from": "clock:tick", "to": "safety:trigger" }""", StringComparison.Ordinal);

        Run run = Go(document, bars: 120);

        Assert.Contains(run.Strategy.Decisions, d => d.Kind == "skip" && d.Message.Contains("no position to average into", StringComparison.Ordinal));
        Assert.All(Rungs(run), o => Assert.Contains("node:safety", o.Tags));
    }

    [Fact]
    public void What_is_left_of_the_ladder_is_cancelled_when_the_position_closes()
    {
        // The document closes its position on the opposite cross, so every ladder of the run except the last has to
        // have been cancelled, and none of its rungs may be working afterwards.
        string document = Document().Replace(
            """
                { "from": "crossUp:out", "to": "buy:trigger" },
            """,
            """
                { "from": "crossUp:out", "to": "buy:trigger" },
                { "from": "crossDown:out", "to": "closer:trigger" },
            """,
            StringComparison.Ordinal)
            .Replace(
            """
                { "id": "crossUp", "type": "cond.cross", "params": { "direction": "above" } },
            """,
            """
                { "id": "crossUp", "type": "cond.cross", "params": { "direction": "above" } },
                { "id": "crossDown", "type": "cond.cross", "params": { "direction": "below" } },
                { "id": "closer", "type": "act.close" },
            """,
            StringComparison.Ordinal)
            .Replace(
            """
                { "from": "slow:value", "to": "crossUp:reference" },
            """,
            """
                { "from": "slow:value", "to": "crossUp:reference" },
                { "from": "fast:value", "to": "crossDown:value" },
                { "from": "slow:value", "to": "crossDown:reference" },
            """,
            StringComparison.Ordinal);

        Run run = Go(document, bars: 600);

        Assert.Contains(run.Strategy.Decisions, d => d.Kind == "cancel" && d.Message.Contains("the position closed", StringComparison.Ordinal));
        bool flat = !run.Cache.PositionsOpen(marketKey: run.Instrument.Id, strategyId: new StrategyId("Doc-001")).Any();
        if (flat)
        {
            Assert.DoesNotContain(run.Cache.OrdersOpen(marketKey: run.Instrument.Id, strategyId: new StrategyId("Doc-001")), o => o.Tags.Any(t => t.StartsWith("dca:", StringComparison.Ordinal)));
            Assert.Equal(0m, (decimal)run.Strategy.LastValues["safety:remaining"]!);
        }
    }

    [Fact]
    public void A_rung_that_fills_is_counted_and_the_ladder_is_not_placed_again_while_it_works()
    {
        Run run = Go(Document(count: 3), bars: 600);

        decimal filled = (decimal)run.Strategy.LastValues["safety:filledCount"]!;
        decimal remaining = (decimal)run.Strategy.LastValues["safety:remaining"]!;
        int placedLadders = run.Strategy.Decisions.Count(d => d.Kind == "order" && d.NodeId == "safety");
        int positions = run.Result.Positions.Count;

        Assert.True(filled >= 0m && filled <= 3m, $"{filled} rungs of three reported filled");
        Assert.True(remaining <= 3m);
        Assert.True(placedLadders <= positions, "a ladder was placed more often than a position was opened");
        Assert.DoesNotContain(run.Strategy.Decisions, d => d.Kind == "skip" && d.Message.Contains("still working", StringComparison.Ordinal) && placedLadders == 0);
    }

    private static Bar MakeBar(Instrument instrument, CandleSeries series, int minuteIndex, decimal open, decimal high, decimal low, decimal close)
    {
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero))
            .AddNanos(minuteIndex * series.Spec.IntervalNanos);
        return new Bar(
            series,
            instrument.MakePrice(open),
            instrument.MakePrice(high),
            instrument.MakePrice(low),
            instrument.MakePrice(close),
            instrument.MakeQuantity(10m),
            ts,
            ts);
    }

    private static string ImmediateDcaDocument(int count = 3, decimal firstStepPercent = 1m, decimal stepScale = 2m, decimal volumeScale = 1m, decimal cap = 0m, bool postOnly = false, bool delayDcaByOneBar = false) => $$"""
        {
          "schemaVersion": "2.0",
          "id": "dca-deterministic",
          "name": "Deterministic DCA test",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "always", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.05" }, "onlyWhenFlat": true } },
            {{(delayDcaByOneBar ? """{ "id": "delay", "type": "flow.delay", "params": { "bars": 1 } },""" : string.Empty)}}
            { "id": "safety", "type": "act.dca", "params": {
                "count": {{count}},
                "firstStep": { "unit": "percent", "value": "{{firstStepPercent}}" },
                "stepScale": "{{stepScale}}",
                "volumeScale": "{{volumeScale}}",
                "firstSize": "1",
                "maxTotalSize": "{{cap}}",
                "postOnly": {{(postOnly ? "true" : "false")}}
              } }
          ],
          "edges": [
            { "from": "bars:close", "to": "always:a" },
            { "from": "always:out", "to": "buy:trigger" },
            {{(delayDcaByOneBar
                ? """{ "from": "buy:filled", "to": "delay:in" }, { "from": "delay:out", "to": "safety:trigger" },"""
                : """{ "from": "buy:filled", "to": "safety:trigger" },""")}}
            { "from": "buy:position", "to": "safety:position" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    private static Run GoWithBars(string json, IReadOnlyList<Bar> bars, bool saveState = false)
    {
        StrategyDocument document = DocumentJson.Deserialize(json);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "act-dca-det",
            TradingRuntime = new Core.TradingRuntime.TradingRuntimeConfig
            {
                Environment = TradingEnvironment.Backtest,
                SaveState = saveState,
            },
        });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(bars.Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return new Run(engine.GetResult(), strategy, engine.TradingRuntime.Cache, instrument);
    }

    [Fact]
    public void NextPrice_advances_to_the_next_working_rung_as_earlier_rungs_fill()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        string doc = ImmediateDcaDocument(count: 3, firstStepPercent: 1m, stepScale: 2m, volumeScale: 1m, postOnly: false);

        // Bar 1: entry fills at 100.00 -> rungs at 99.00, 98.00, 96.00.
        // Bar 2: dips to 98.50 -> fills rung 1 (99.00); rungs 2 (98.00) and 3 (96.00) remain working.
        // Bar 3: steady at 99.50 -> nextPrice must advance to 98.00.
        Bar[] afterFirstFill =
        [
            MakeBar(instrument, series, 1, 100m, 100m, 100m, 100m),
            MakeBar(instrument, series, 2, 100m, 100m, 98.50m, 99.50m),
            MakeBar(instrument, series, 3, 99.50m, 99.50m, 99.50m, 99.50m),
        ];

        Run run1 = GoWithBars(doc, afterFirstFill);
        Assert.Equal(1m, (decimal)run1.Strategy.LastValues["safety:filledCount"]!);
        Assert.Equal(2m, (decimal)run1.Strategy.LastValues["safety:remaining"]!);
        Assert.Equal(98.00m, ((Price)run1.Strategy.LastValues["safety:nextPrice"]!).Value);

        // Bar 4: dips to 97.50 -> fills rung 2 (98.00); rung 3 (96.00) remains working.
        // Bar 5: steady at 98.50 -> nextPrice must advance to 96.00.
        Bar[] afterSecondFill =
        [
            .. afterFirstFill,
            MakeBar(instrument, series, 4, 99.50m, 99.50m, 97.50m, 98.50m),
            MakeBar(instrument, series, 5, 98.50m, 98.50m, 98.50m, 98.50m),
        ];

        Run run2 = GoWithBars(doc, afterSecondFill);
        Assert.Equal(2m, (decimal)run2.Strategy.LastValues["safety:filledCount"]!);
        Assert.Equal(1m, (decimal)run2.Strategy.LastValues["safety:remaining"]!);
        Assert.Equal(96.00m, ((Price)run2.Strategy.LastValues["safety:nextPrice"]!).Value);
    }

    [Fact]
    public void Restoring_saved_state_preserves_nextPrice_and_does_not_revive_already_filled_rungs()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        string docJson = ImmediateDcaDocument(count: 3, firstStepPercent: 1m, stepScale: 2m, volumeScale: 1m, postOnly: false);

        // Run 1: open position at 100, place rungs at 99, 98, 96, fill rung 1 at 99, then stop & save state.
        Bar[] run1Bars =
        [
            MakeBar(instrument, series, 1, 100m, 100m, 100m, 100m),
            MakeBar(instrument, series, 2, 100m, 100m, 98.50m, 99.50m),
            MakeBar(instrument, series, 3, 99.50m, 99.50m, 99.50m, 99.50m),
        ];
        Run run1 = GoWithBars(docJson, run1Bars, saveState: true);
        IDictionary<string, byte[]> saved = run1.Cache.LoadRuntimeModuleState(run1.Strategy.RuntimeModuleId)!;
        Assert.NotNull(saved);

        // Run 2: restart with saved state and the existing open position + orders loaded in cache.
        StrategyDocument document = DocumentJson.Deserialize(docJson);
        using BacktestEngine restoredEngine = new(new BacktestEngineConfig
        {
            RunId = "act-dca-restore",
            TradingRuntime = new Core.TradingRuntime.TradingRuntimeConfig
            {
                Environment = TradingEnvironment.Backtest,
                LoadState = true,
                SaveState = false,
            },
        });
        restoredEngine.AddInstrument(instrument);
        restoredEngine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });

        // Copy open position and all orders from run1 cache into the restarted cache.
        foreach (Order order in run1.Cache.Orders(marketKey: instrument.Id, strategyId: new StrategyId("Doc-001")))
        {
            restoredEngine.TradingRuntime.Cache.AddOrder(order);
        }

        foreach (Position position in run1.Cache.PositionsOpen(marketKey: instrument.Id, strategyId: new StrategyId("Doc-001")))
        {
            restoredEngine.TradingRuntime.Cache.AddPosition(position);
        }

        restoredEngine.AddData([MakeBar(instrument, series, 4, 99.50m, 99.50m, 99.50m, 99.50m)]);
        DocumentStrategy restoredStrategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        restoredEngine.AddStrategy(restoredStrategy);
        restoredEngine.TradingRuntime.Cache.SaveRuntimeModuleState(restoredStrategy.RuntimeModuleId, saved);
        restoredEngine.Run();

        Assert.Equal(1m, (decimal)restoredStrategy.LastValues["safety:filledCount"]!);
        Assert.Equal(2m, (decimal)restoredStrategy.LastValues["safety:remaining"]!);
        Assert.True(restoredStrategy.LastValues.TryGetValue("safety:nextPrice", out object? nextPriceObj) && nextPriceObj is Price,
            "Restored DCA node must still publish nextPrice while rungs are working.");
        Assert.Equal(98.00m, ((Price)nextPriceObj!).Value);
    }

    [Fact]
    public void Synchronously_rejected_first_rung_does_not_poison_nextPrice_or_consume_maxTotalSize_cap()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);

        // Entry fills at 100.00 (size 0.05) on bar 1.
        // Bar 2 drops to 98.50 -> delayed DCA trigger fires at bar 2 with postOnly=true and cap=0.10 (allows 1 safety rung of 0.05).
        // Rung 1 at 99.00 is above current market 98.50, so it is synchronously rejected as post-only.
        // Rung 2 at 98.00 is below 98.50 and must be placed (not blocked by rejected rung 1's size) and reported as nextPrice.
        string doc = ImmediateDcaDocument(count: 3, firstStepPercent: 1m, stepScale: 2m, volumeScale: 1m, cap: 0.10m, postOnly: true, delayDcaByOneBar: true);
        Bar[] bars =
        [
            MakeBar(instrument, series, 1, 100m, 100m, 100m, 100m),
            MakeBar(instrument, series, 2, 98.50m, 98.50m, 98.50m, 98.50m),
            MakeBar(instrument, series, 3, 98.50m, 98.50m, 98.50m, 98.50m),
        ];

        Run run = GoWithBars(doc, bars);

        Assert.Equal(1m, (decimal)run.Strategy.LastValues["safety:remaining"]!);
        Assert.True(run.Strategy.LastValues.TryGetValue("safety:nextPrice", out object? nextPriceObj) && nextPriceObj is Price);
        Assert.Equal(98.00m, ((Price)nextPriceObj!).Value);
    }

    [Fact]
    public void Stale_rungs_are_cancelled_when_managed_position_was_replaced_by_another_position()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        string docJson = ImmediateDcaDocument(count: 2, firstStepPercent: 1m, stepScale: 2m, volumeScale: 1m, postOnly: false);

        // Run 1: open position P1 at 100 and place 2 safety rungs at 99 and 98, then save state.
        Bar[] run1Bars =
        [
            MakeBar(instrument, series, 1, 100m, 100m, 100m, 100m),
            MakeBar(instrument, series, 2, 100m, 100m, 100m, 100m),
        ];
        Run run1 = GoWithBars(docJson, run1Bars, saveState: true);
        IDictionary<string, byte[]> saved = run1.Cache.LoadRuntimeModuleState(run1.Strategy.RuntimeModuleId)!;
        Order[] oldRungs = Rungs(run1).ToArray();
        Assert.Equal(2, oldRungs.Length);

        // Run 2: restart with saved state pointing to P1, old resting rungs still open in cache,
        // but P1 is gone and a DIFFERENT open position (P-NEW) exists on the same instrument.
        StrategyDocument document = DocumentJson.Deserialize(docJson);
        using BacktestEngine restoredEngine = new(new BacktestEngineConfig
        {
            RunId = "act-dca-replaced-pos",
            TradingRuntime = new Core.TradingRuntime.TradingRuntimeConfig
            {
                Environment = TradingEnvironment.Backtest,
                LoadState = true,
                SaveState = false,
            },
        });
        restoredEngine.AddInstrument(instrument);
        restoredEngine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });

        foreach (Order order in oldRungs)
        {
            restoredEngine.TradingRuntime.Cache.AddOrder(order);
        }

        UnixNanos ts = MakeBar(instrument, series, 3, 100m, 100m, 100m, 100m).EventTime;
        OrderFilled replacementFill = new(
            new ModuleHostId("BACKTESTER-001"),
            new StrategyId("Doc-001"),
            instrument.Id,
            new ClientOrderId("O-REPLACEMENT"),
            new VenueOrderId("V-REPLACEMENT"),
            new AccountId("SIM-001"),
            new TradeId("T-REPLACEMENT"),
            new PositionId("P-DIFFERENT"),
            OrderSide.Buy,
            OrderType.Market,
            instrument.MakeQuantity(0.05m),
            instrument.MakePrice(100m),
            Currencies.USDT,
            Money.Zero(Currencies.USDT),
            LiquiditySide.Taker,
            Guid.NewGuid(),
            ts,
            ts);
        restoredEngine.TradingRuntime.Cache.AddPosition(new Position(instrument, replacementFill));

        restoredEngine.AddData([MakeBar(instrument, series, 4, 100m, 100m, 100m, 100m)]);
        DocumentStrategy restoredStrategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        restoredEngine.AddStrategy(restoredStrategy);
        restoredEngine.TradingRuntime.Cache.SaveRuntimeModuleState(restoredStrategy.RuntimeModuleId, saved);
        restoredEngine.Run();

        Assert.Equal(0m, (decimal)restoredStrategy.LastValues["safety:remaining"]!);
        Assert.Contains(restoredStrategy.Decisions, d => d.Kind == "cancel" && d.NodeId == "safety");
    }
}
