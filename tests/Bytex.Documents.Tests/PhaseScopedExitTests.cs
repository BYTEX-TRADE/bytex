using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: risk.exit cancels the stop and target of a closed position on its own next frame. When it sits in a management
// phase and another node's close moves the document out of that phase, that next frame only comes when the phase is
// entered again - after the next entry has filled - so the previous trade's stop and target stay working while the
// strategy is flat and are still there when the next position opens.
public sealed class PhaseScopedExitTests
{
    private const string ExitInManagePhase = """
        {
          "schemaVersion": "2.0",
          "id": "phase-scoped-exit",
          "name": "risk.exit in the management phase",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "fast", "type": "ind.ema", "params": { "period": 10 } },
            { "id": "slow", "type": "ind.ema", "params": { "period": 30 } },
            { "id": "crossUp", "type": "cond.cross", "params": { "direction": "above" } },
            { "id": "crossDown", "type": "cond.cross", "params": { "direction": "below" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.05 }, "onlyWhenFlat": true } },
            { "id": "protect", "type": "risk.exit", "params": { "stop": { "anchor": "entry", "offset": { "unit": "percent", "value": 20 } }, "target": { "unit": "percent", "value": 20 }, "trail": { "enabled": false } } },
            { "id": "closer", "type": "act.close" }
          ],
          "edges": [
            { "from": "bars:bars", "to": "fast:bars" },
            { "from": "bars:bars", "to": "slow:bars" },
            { "from": "fast:value", "to": "crossUp:value" },
            { "from": "slow:value", "to": "crossUp:reference" },
            { "from": "fast:value", "to": "crossDown:value" },
            { "from": "slow:value", "to": "crossDown:reference" },
            { "from": "crossUp:out", "to": "buy:trigger" },
            { "from": "buy:position", "to": "protect:position" },
            { "from": "crossDown:out", "to": "closer:trigger" }
          ],
          "phases": [
            { "id": "entry", "name": "Entry", "nodes": [ "crossUp" ], "initial": true },
            { "id": "manage", "name": "In position", "nodes": [ "protect", "closer" ] }
          ],
          "transitions": [
            { "from": "entry", "to": "manage", "on": "buy:filled" },
            { "from": "manage", "to": "entry", "on": "closer:done" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    [Fact]
    public void A_phase_scoped_risk_exit_cancels_its_stop_and_target_when_another_node_closes_the_position_and_the_phase_is_left()
    {
        StrategyDocument doc = DocumentJson.Deserialize(ExitInManagePhase);
        Assert.True(new DocumentValidator().Validate(doc).IsValid);

        Instrument instrument = Fixtures.BtcUsdt();
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "test" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(Fixtures.RandomWalkBars(instrument, Fixtures.MinuteBars(instrument), 3000).Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = doc, StrategyId = new StrategyId("Doc-001") }, NodeCatalog.Default);
        engine.AddStrategy(strategy);
        engine.Run();

        List<Position> positions = engine.Cache.Positions().OrderBy(p => p.TsOpened).ToList();
        List<Order> exits = engine.Cache.Orders(strategyId: new StrategyId("Doc-001")).Where(o => o.Tags.Contains("node:protect")).ToList();

        // The premise: risk.exit protected the trades, and act.close took them out, not the stop or the target.
        Assert.True(positions.Count > 3, $"expected several trades, got {positions.Count}");
        Assert.NotEmpty(exits);
        Assert.DoesNotContain(exits, o => o.Status == OrderStatus.Filled);

        foreach (Order exit in exits)
        {
            Position protectedPosition = positions.Last(p => p.TsOpened <= exit.CreatedTime);
            UnixNanos closed = protectedPosition.TsClosed ?? UnixNanos.MaxValue;
            Position? next = positions.FirstOrDefault(p => p.TsOpened > protectedPosition.TsOpened);
            Assert.True(exit.TsLast <= closed,
                $"{string.Join(',', exit.Tags)} {exit.ClientOrderId} of {protectedPosition.Id} (closed {closed}) was still working until {exit.TsLast}" +
                (next is null ? string.Empty : $", after the next position {next.Id} opened at {next.TsOpened}"));
        }
    }
}
