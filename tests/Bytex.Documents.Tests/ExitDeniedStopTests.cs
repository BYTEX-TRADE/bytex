using Bytex.Backtest;
using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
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

public sealed class ExitDeniedStopTests
{
    [Fact]
    public void Risk_exit_places_its_stop_again_after_the_first_one_was_denied_during_a_halt()
    {
        const string json = """
            {
              "schemaVersion": "2.0", "id": "halt-probe", "name": "Halt probe",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "signal", "type": "cond.compare", "params": { "op": "gt", "value": "99.5" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "1" } } },
                { "id": "guard", "type": "risk.exit", "params": {
                    "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "4" } },
                    "target": { "unit": "none" }, "trail": { "enabled": false }
                } }
              ],
              "edges": [
                { "from": "bars:close", "to": "signal:a" },
                { "from": "signal:out", "to": "buy:trigger" },
                { "from": "buy:position", "to": "guard:position" }
              ],
              "repeat": { "enabled": false }
            }
            """;
        StrategyDocument document = DocumentJson.Deserialize(json);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "halt-probe",
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Backtest },
        });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(10_000m, Currencies.USDT)],
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        });

        // Bar 1 opens the position, then a host halts the node until bar 3: the entry was already in, so it fills, but
        // the protective stop risk.exit sends for it is denied TRADING_HALTED. The node is released before bar 3 is
        // evaluated, and bar 4 trades through the 4% stop at 96.
        (decimal Open, decimal High, decimal Low, decimal Close)[] candles =
        [
            (100m, 100m, 100m, 100m),
            (100m, 100m, 99m, 99m),
            (99m, 99m, 98m, 99m),
            (99m, 99m, 90m, 90m),
            (90m, 90m, 90m, 90m),
        ];
        List<IData> data = [];
        int minute = 1;
        foreach ((decimal open, decimal high, decimal low, decimal close) in candles)
        {
            UnixNanos timestamp = UnixNanos.FromSeconds(1_735_689_600 + 60 * minute++);
            data.Add(new Bar(series, instrument.MakePrice(open), instrument.MakePrice(high), instrument.MakePrice(low),
                instrument.MakePrice(close), instrument.MakeQuantity(100m), timestamp, timestamp));
        }

        engine.AddData(data);
        UnixNanos release = data[2].EventTime;
        var policy = engine.TradingRuntime.OrderPolicy;
        engine.TradingRuntime.MessageBus.Subscribe(Topics.AllOrderEvents, m =>
        {
            if (m is OrderFilled { } fill && engine.TradingRuntime.Cache.Order(fill.ClientOrderId) is { IsReduceOnly: false })
            {
                policy.SetTradingState(TradingState.Halted);
            }
        });
        engine.TradingRuntime.MessageBus.Subscribe(Topics.AllBars, m =>
        {
            if (m is Bar bar && bar.EventTime >= release && policy.TradingState == TradingState.Halted)
            {
                policy.SetTradingState(TradingState.Active);
            }
        }, priority: 100);

        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Guard-001") });
        engine.AddStrategy(strategy);
        engine.Run();

        ICache cache = engine.TradingRuntime.Cache;
        Assert.Contains(cache.Orders(), o => o.IsReduceOnly && o.Status == OrderStatus.Denied);
        Assert.Contains(cache.Orders(), o => o.Type == OrderType.StopMarket && o.Status == OrderStatus.Filled);
        Assert.Empty(cache.PositionsOpen());
    }
}
