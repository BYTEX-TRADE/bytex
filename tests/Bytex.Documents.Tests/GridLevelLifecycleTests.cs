using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.TradingRuntime;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class GridLevelLifecycleTests
{
    private static readonly StrategyId _strategy = new("Doc-001");

    private static Bar MakeBar(Instrument instrument, CandleSeries series, int minute, decimal price)
    {
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero))
            .AddNanos(minute * series.Spec.IntervalNanos);
        return new Bar(
            series,
            instrument.MakePrice(price),
            instrument.MakePrice(price + 1m),
            instrument.MakePrice(price - 1m),
            instrument.MakePrice(price),
            instrument.MakeQuantity(10m),
            ts,
            ts);
    }

    [Fact]
    public void Canceling_grid_orders_externally_removes_dead_levels_and_allows_rearming()
    {
        // Bars 1..6 stay flat at 100. Grid buys from 80 to 90 (below market, so resting).
        // On bar 2, act.cancel cancels every open order. Without dead-level cleanup, the grid stays
        // armed with 5 zombie levels and 0 resting orders for the rest of the run.
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "grid-external-cancel",
              "name": "Grid recovers after external cancel",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "always", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                { "id": "low", "type": "level.pinned", "params": { "price": "80" } },
                { "id": "high", "type": "level.pinned", "params": { "price": "90" } },
                { "id": "cancelTimer", "type": "flow.timer", "params": { "everyBars": 2, "fireImmediately": false } },
                { "id": "cancelOnce", "type": "cond.once" },
                { "id": "cancel", "type": "act.cancel", "params": { "scope": "all" } },
                { "id": "grid", "type": "act.grid", "params": {
                    "levels": 5,
                    "profitPerGrid": "1",
                    "sizePerLevel": "0.1",
                    "side": "buy",
                    "postOnly": false
                  } }
              ],
              "edges": [
                { "from": "bars:close", "to": "always:a" },
                { "from": "always:out", "to": "grid:enable" },
                { "from": "low:price", "to": "grid:from" },
                { "from": "high:price", "to": "grid:to" },
                { "from": "cancelTimer:tick", "to": "cancelOnce:in" },
                { "from": "cancelOnce:out", "to": "cancel:trigger" }
              ]
            }
            """;

        StrategyDocument document = DocumentJson.Deserialize(json);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "grid-cancel" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(Enumerable.Range(1, 6).Select(m => (IData)MakeBar(instrument, series, m, 100m)));

        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = _strategy });
        engine.AddStrategy(strategy);
        engine.Run();

        int armedEvents = strategy.Decisions.Count(d => d.NodeId == "grid" && d.Kind == "order" && d.Message.Contains("grid armed:", StringComparison.Ordinal));
        IReadOnlyList<Order> entryOrders = [.. engine.TradingRuntime.Cache.Orders(marketKey: instrument.Id, strategyId: _strategy).Where(o => o.Tags.Contains("grid:entry"))];

        Assert.Equal(2, armedEvents);
        Assert.Equal(10, entryOrders.Count);
        Assert.Contains(strategy.Decisions, d => d.NodeId == "grid" && d.Message.Contains("left the grid", StringComparison.Ordinal));
    }

    [Fact]
    public void Unfilled_ioc_grid_orders_do_not_leave_zombie_levels_armed()
    {
        // IOC limit buy orders below market cancel immediately without filling.
        // The grid must not report itself armed with 5 levels when zero orders are working.
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "grid-ioc-unfilled",
              "name": "Grid IOC orders do not leave zombie levels",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "always", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                { "id": "low", "type": "level.pinned", "params": { "price": "80" } },
                { "id": "high", "type": "level.pinned", "params": { "price": "90" } },
                { "id": "grid", "type": "act.grid", "params": {
                    "levels": 5,
                    "profitPerGrid": "1",
                    "sizePerLevel": "0.1",
                    "side": "buy",
                    "tif": "ioc",
                    "postOnly": false
                  } }
              ],
              "edges": [
                { "from": "bars:close", "to": "always:a" },
                { "from": "always:out", "to": "grid:enable" },
                { "from": "low:price", "to": "grid:from" },
                { "from": "high:price", "to": "grid:to" }
              ]
            }
            """;

        StrategyDocument document = DocumentJson.Deserialize(json);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "grid-ioc" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData([MakeBar(instrument, series, 1, 100m)]);

        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = _strategy });
        engine.AddStrategy(strategy);
        engine.Run();

        Assert.False((bool)strategy.LastValues["grid:armed"]!);
        Assert.Equal(0m, (decimal)strategy.LastValues["grid:levels"]!);
        Assert.Contains(strategy.Decisions, d => d.NodeId == "grid" && d.Kind == "skip" && d.Message.Contains("no levels left", StringComparison.Ordinal));
    }

    [Fact]
    public void Restarting_a_grid_whose_saved_orders_closed_offline_cleans_up_and_rearms()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "grid-restart-closed-orders",
              "name": "Grid restarts over canceled orders",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "always", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                { "id": "low", "type": "level.pinned", "params": { "price": "80" } },
                { "id": "high", "type": "level.pinned", "params": { "price": "90" } },
                { "id": "grid", "type": "act.grid", "params": {
                    "levels": 3,
                    "profitPerGrid": "1",
                    "sizePerLevel": "0.1",
                    "side": "buy",
                    "postOnly": false
                  } }
              ],
              "edges": [
                { "from": "bars:close", "to": "always:a" },
                { "from": "always:out", "to": "grid:enable" },
                { "from": "low:price", "to": "grid:from" },
                { "from": "high:price", "to": "grid:to" }
              ]
            }
            """;

        StrategyDocument document = DocumentJson.Deserialize(json);
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);

        // Build saved state representing a crash while armed with 3 resting entry orders,
        // and seed the restarted engine's cache with those 3 orders already Canceled.
        UnixNanos t0 = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Order[] canceledOrders = Enumerable.Range(1, 3).Select(i =>
        {
            ClientOrderId cid = new($"O-SAVED-{i}");
            LimitOrder order = LimitOrder.Create(
                new OrderParams
                {
                    ModuleHostId = new ModuleHostId("BACKTESTER-001"),
                    StrategyId = _strategy,
                    MarketKey = instrument.Id,
                    ClientOrderId = cid,
                    Side = OrderSide.Buy,
                    Quantity = instrument.MakeQuantity(0.1m),
                    Tags = [$"grid:{i}", "grid:entry", "node:grid"],
                    InitId = Guid.NewGuid(),
                    CreatedTime = t0,
                },
                instrument.MakePrice(80m + ((i - 1) * 5m)));
            order.Apply(new OrderSubmitted(order.ModuleHostId, _strategy, instrument.Id, cid, new AccountId("SIM-001"), Guid.NewGuid(), t0, t0));
            order.Apply(new OrderAccepted(order.ModuleHostId, _strategy, instrument.Id, cid, new VenueOrderId($"V-SAVED-{i}"), new AccountId("SIM-001"), Guid.NewGuid(), t0, t0));
            order.Apply(new OrderCanceled(order.ModuleHostId, _strategy, instrument.Id, cid, new VenueOrderId($"V-SAVED-{i}"), new AccountId("SIM-001"), Guid.NewGuid(), t0, t0));
            return (Order)order;
        }).ToArray();

        string savedJson = """
            {
              "phase": null,
              "index": 1,
              "hadPosition": false,
              "nodes": {
                "grid": {
                  "armed": true,
                  "roundTrips": 2,
                  "levels": [
                    { "key": "1", "price": 80, "size": 0.1, "roundTrips": 1, "entry": { "id": "O-SAVED-1", "submittedAt": 0, "working": true }, "exit": { "working": false } },
                    { "key": "2", "price": 85, "size": 0.1, "roundTrips": 1, "entry": { "id": "O-SAVED-2", "submittedAt": 0, "working": true }, "exit": { "working": false } },
                    { "key": "3", "price": 90, "size": 0.1, "roundTrips": 0, "entry": { "id": "O-SAVED-3", "submittedAt": 0, "working": true }, "exit": { "working": false } }
                  ]
                }
              }
            }
            """;

        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "grid-restart",
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Backtest, LoadState = true, SaveState = false },
        });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        foreach (Order canceled in canceledOrders)
        {
            engine.TradingRuntime.Cache.AddOrder(canceled);
        }

        engine.AddData(Enumerable.Range(1, 3).Select(m => (IData)MakeBar(instrument, series, m, 100m)));
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = _strategy });
        engine.AddStrategy(strategy);
        engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["document"] = System.Text.Encoding.UTF8.GetBytes(savedJson),
        });
        engine.Run();

        Assert.Contains(strategy.Decisions, d => d.NodeId == "grid" && d.Kind == "order" && d.Message.Contains("grid armed: 3 levels", StringComparison.Ordinal));
        Assert.Equal(2m, (decimal)strategy.LastValues["grid:roundTrips"]!);
        IReadOnlyList<Order> newOrders = [.. engine.TradingRuntime.Cache.Orders(marketKey: instrument.Id, strategyId: _strategy).Where(o => !o.ClientOrderId.Value.StartsWith("O-SAVED-", StringComparison.Ordinal))];
        Assert.Equal(3, newOrders.Count);
    }
}
