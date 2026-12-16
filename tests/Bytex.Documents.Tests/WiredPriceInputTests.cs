using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

public sealed class WiredPriceInputTests
{
    private static readonly UnixNanos Start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private const long Minute = 60_000_000_000L;

    private static (BacktestResult Result, DocumentStrategy Strategy) RunScripted(StrategyDocument document, int barCount = 5)
    {
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        CurrencyPair instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        List<IData> bars = new(barCount);
        for (int i = 0; i < barCount; i++)
        {
            UnixNanos ts = Start.AddNanos(i * Minute);
            Price close = instrument.MakePrice(100m + i);
            bars.Add(new Bar(series, close, close, close, close, instrument.MakeQuantity(10m), ts, ts));
        }

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "wired-price" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        });
        engine.AddData(bars);
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return (engine.GetResult(), strategy);
    }

    [Fact]
    public void Act_order_skips_when_wired_price_input_has_no_value_yet()
    {
        StrategyDocument document = DocumentJson.Deserialize("""
            {
              "schemaVersion": "2.0",
              "id": "order-wired-price-absent",
              "name": "Limit order waiting on unwarmed price",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "slow", "type": "ind.ema", "params": { "period": 50 } },
                { "id": "gate", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "limit", "sizing": { "mode": "fixed", "value": "0.1" }, "onlyWhenFlat": true } }
              ],
              "edges": [
                { "from": "bars:bars", "to": "slow:bars" },
                { "from": "bars:close", "to": "gate:a" },
                { "from": "gate:out", "to": "buy:trigger" },
                { "from": "slow:value", "to": "buy:price" }
              ]
            }
            """);

        (BacktestResult result, DocumentStrategy strategy) = RunScripted(document, barCount: 5);

        Assert.Empty(result.Orders);
        Assert.Contains(strategy.Decisions, d => d.Kind == "skip" && d.NodeId == "buy" && d.Message.Contains("price", StringComparison.Ordinal));
    }

    [Fact]
    public void Act_bracket_skips_when_wired_entry_input_has_no_value_yet()
    {
        StrategyDocument document = DocumentJson.Deserialize("""
            {
              "schemaVersion": "2.0",
              "id": "bracket-wired-entry-absent",
              "name": "Bracket waiting on unwarmed entry price",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "slow", "type": "ind.ema", "params": { "period": 50 } },
                { "id": "gate", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                { "id": "stopAt", "type": "level.pinned", "params": { "price": "90" } },
                { "id": "targetAt", "type": "level.pinned", "params": { "price": "120" } },
                { "id": "enter", "type": "act.bracket", "params": { "side": "buy", "sizing": { "mode": "fixed", "value": "0.1" }, "onlyWhenFlat": true } }
              ],
              "edges": [
                { "from": "bars:bars", "to": "slow:bars" },
                { "from": "bars:close", "to": "gate:a" },
                { "from": "gate:out", "to": "enter:trigger" },
                { "from": "slow:value", "to": "enter:entry" },
                { "from": "stopAt:price", "to": "enter:stop" },
                { "from": "targetAt:price", "to": "enter:target" }
              ]
            }
            """);

        (BacktestResult result, DocumentStrategy strategy) = RunScripted(document, barCount: 5);

        Assert.Empty(result.Orders);
        Assert.Contains(strategy.Decisions, d => d.Kind == "skip" && d.NodeId == "enter" && d.Message.Contains("entry", StringComparison.Ordinal));
    }

    [Fact]
    public void Risk_sizing_reports_not_ok_and_publishes_no_quantity_when_wired_entry_has_no_value_yet()
    {
        StrategyDocument document = DocumentJson.Deserialize("""
            {
              "schemaVersion": "2.0",
              "id": "sizing-wired-entry-absent",
              "name": "Sizing waiting on unwarmed entry price",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "slow", "type": "ind.ema", "params": { "period": 50 } },
                { "id": "stopAt", "type": "level.pinned", "params": { "price": "90" } },
                { "id": "size", "type": "risk.sizing", "params": { "sizing": { "mode": "riskPercent", "value": "1" } } },
                { "id": "never", "type": "cond.compare", "params": { "op": "lt", "value": "0" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.1" } } }
              ],
              "edges": [
                { "from": "bars:bars", "to": "slow:bars" },
                { "from": "slow:value", "to": "size:entry" },
                { "from": "stopAt:price", "to": "size:stop" },
                { "from": "bars:close", "to": "never:a" },
                { "from": "never:out", "to": "buy:trigger" }
              ]
            }
            """);

        (_, DocumentStrategy strategy) = RunScripted(document, barCount: 5);

        Assert.Equal(false, strategy.LastValues["size:ok"]);
        Assert.False(strategy.LastValues.ContainsKey("size:quantity"));
    }

    [Fact]
    public void Risk_sizing_and_act_order_proceed_normally_once_wired_price_becomes_ready()
    {
        StrategyDocument document = DocumentJson.Deserialize("""
            {
              "schemaVersion": "2.0",
              "id": "wired-price-ready-control",
              "name": "Wired price acts once indicator warms up",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "sma", "type": "ind.sma", "params": { "period": 3 } },
                { "id": "stopAt", "type": "level.pinned", "params": { "price": "90" } },
                { "id": "size", "type": "risk.sizing", "params": { "sizing": { "mode": "notional", "value": "1000" } } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "limit", "sizing": { "mode": "fixed", "value": "0.1" }, "onlyWhenFlat": true } }
              ],
              "edges": [
                { "from": "bars:bars", "to": "sma:bars" },
                { "from": "sma:value", "to": "size:entry" },
                { "from": "stopAt:price", "to": "size:stop" },
                { "from": "sma:ready", "to": "buy:trigger" },
                { "from": "sma:value", "to": "buy:price" }
              ]
            }
            """);

        // Bars: 100, 101, 102 -> SMA(3) = 101 on bar 3 -> buy limit placed at 101, notional 1000 / 101 = 9.900990.
        (BacktestResult result, DocumentStrategy strategy) = RunScripted(document, barCount: 3);

        Assert.Equal(true, strategy.LastValues["size:ok"]);
        Assert.Equal(9.900990m, (decimal)strategy.LastValues["size:quantity"]!);
        Assert.Single(result.Orders);
        Assert.Equal(101m, result.Orders[0].Price!.Value.Value);
    }
}
