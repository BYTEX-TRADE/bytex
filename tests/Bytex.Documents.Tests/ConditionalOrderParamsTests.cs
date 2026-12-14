using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class ConditionalOrderParamsTests
{
    private static IReadOnlyList<Order> RunSingleOrder(string orderType, string tif, bool postOnly, decimal triggerPrice)
    {
        string json = $$"""
            {
              "schemaVersion": "2.0",
              "id": "conditional-order-params",
              "name": "Conditional order parameters",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "timer", "type": "flow.timer", "params": { "everyBars": 1, "fireImmediately": true } },
                { "id": "level", "type": "level.pinned", "params": { "price": {{triggerPrice}} } },
                { "id": "entry", "type": "act.order", "params": {
                    "side": "buy",
                    "orderType": "{{orderType}}",
                    "tif": "{{tif}}",
                    "postOnly": {{(postOnly ? "true" : "false")}},
                    "sizing": { "mode": "fixed", "value": "0.05" },
                    "onlyWhenFlat": true
                  } }
              ],
              "edges": [
                { "from": "timer:tick", "to": "entry:trigger" },
                { "from": "level:price", "to": "entry:price" }
              ],
              "repeat": { "enabled": false }
            }
            """;

        StrategyDocument document = DocumentJson.Deserialize(json);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "conditional-order-params" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });

        UnixNanos start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        List<IData> bars =
        [
            new Bar(series, instrument.MakePrice(50_000m), instrument.MakePrice(50_100m), instrument.MakePrice(49_900m), instrument.MakePrice(50_000m), instrument.MakeQuantity(10m), start, start),
            new Bar(series, instrument.MakePrice(50_000m), instrument.MakePrice(50_100m), instrument.MakePrice(49_900m), instrument.MakePrice(50_000m), instrument.MakeQuantity(10m), start.AddNanos(UnixNanos.NanosPerMinute), start.AddNanos(UnixNanos.NanosPerMinute)),
        ];
        engine.AddData(bars);

        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Cond-001") });
        engine.AddStrategy(strategy);
        engine.Run();

        return engine.TradingRuntime.Cache.Orders(marketKey: instrument.Id, strategyId: new StrategyId("Cond-001"));
    }

    [Theory]
    [InlineData("stopMarket", "day", TimeInForce.Day, 52_000)]
    [InlineData("stopLimit", "day", TimeInForce.Day, 52_000)]
    [InlineData("marketIfTouched", "day", TimeInForce.Day, 48_000)]
    [InlineData("limitIfTouched", "day", TimeInForce.Day, 48_000)]
    [InlineData("stopLimit", "ioc", TimeInForce.Ioc, 52_000)]
    [InlineData("limitIfTouched", "fok", TimeInForce.Fok, 48_000)]
    public void Conditional_orders_preserve_configured_time_in_force(string orderType, string tif, TimeInForce expectedTif, decimal triggerPrice)
    {
        IReadOnlyList<Order> orders = RunSingleOrder(orderType, tif, postOnly: false, triggerPrice);

        Order order = Assert.Single(orders);
        Assert.Equal(expectedTif, order.TimeInForce);
    }

    [Theory]
    [InlineData("stopLimit", 52_000)]
    [InlineData("limitIfTouched", 48_000)]
    public void Conditional_limit_orders_preserve_post_only(string orderType, decimal triggerPrice)
    {
        IReadOnlyList<Order> orders = RunSingleOrder(orderType, "gtc", postOnly: true, triggerPrice);

        Order order = Assert.Single(orders);
        Assert.True(order.IsPostOnly);
    }
}
