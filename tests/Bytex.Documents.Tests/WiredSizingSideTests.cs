using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

public sealed class WiredSizingSideTests
{
    // Either the account spends 950 of its 1000 USDT on 0.019 BTC, or it starts with that BTC and no USDT at all.
    // Selling it needs no USDT, so a sell sized by the same rule must send all of it, whether the rule sits on the
    // order or on a risk.sizing node wired to it.
    [Theory]
    [InlineData(false, 1000, 0)]
    [InlineData(true, 1000, 0)]
    [InlineData(true, 0, 0.019)]
    public void A_sell_is_not_capped_by_the_quote_balance(bool wired, int startingQuote, double startingBase)
    {
        string sellQuantity = wired ? """{ "from": "size:quantity", "to": "sell:quantity" },""" : "";
        string source = $$"""
            {
              "schemaVersion": "2.0",
              "id": "wired-sizing-side",
              "name": "Buy, then sell through risk.sizing",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "up", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                { "id": "size", "type": "risk.sizing", "params": { "sizing": { "mode": "fixed", "value": "0.019" } } },
                { "id": "timer", "type": "flow.timer", "params": { "everyBars": 2 } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "onlyWhenFlat": true, "sizing": { "mode": "fixed", "value": "0.019" } } },
                { "id": "sell", "type": "act.order", "params": { "side": "sell", "orderType": "market", "onlyWhenFlat": false, "sizing": { "mode": "fixed", "value": "0.019" } } }
              ],
              "edges": [
                { "from": "bars:close", "to": "up:a" },
                { "from": "up:out", "to": "buy:trigger" },
                {{sellQuantity}}
                { "from": "timer:tick", "to": "sell:trigger" }
              ]
            }
            """;
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries candleSeries = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "wired-sizing-side" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(startingQuote, Currencies.USDT), new Money((decimal)startingBase, Currencies.BTC)],
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        });
        engine.AddData(Enumerable.Range(1, 3).Select(minute =>
        {
            Price price = instrument.MakePrice(50_000m);
            UnixNanos time = UnixNanos.FromSeconds(60L * minute);
            return (IData)new Bar(candleSeries, price, price, price, price, instrument.MakeQuantity(10m), time, time);
        }));
        DocumentStrategy strategy = new(new DocumentStrategyConfig
        {
            Document = DocumentJson.Deserialize(source), StrategyId = new StrategyId("Doc-001"),
        });
        engine.AddStrategy(strategy);

        engine.Run();

        BacktestResult result = engine.GetResult();
        Assert.Equal(0.019m, Assert.Single(result.Fills, f => f.Side == OrderSide.Sell).LastQty.Value);
    }
}
