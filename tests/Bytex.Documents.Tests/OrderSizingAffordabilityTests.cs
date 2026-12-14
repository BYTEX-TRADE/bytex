using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class OrderSizingAffordabilityTests
{
    private static CryptoPerpetual Perp() => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("BTCUSDT-PERP"), Fixtures.Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 6,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.000001m, 6),
        MinQuantity = new Quantity(0.00001m, 6),
        MarginInit = 0.10m,
        MarginMaint = 0.05m,
    });

    private static List<Bar> FlatBars(Instrument instrument, CandleSeries series, decimal price, int count)
    {
        List<Bar> bars = new(count);
        UnixNanos start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Price p = instrument.MakePrice(price);
        Quantity v = instrument.MakeQuantity(10m);
        for (int i = 0; i < count; i++)
        {
            UnixNanos ts = start.Add(TimeSpan.FromMinutes(i + 1));
            bars.Add(new Bar(series, p, p, p, p, v, ts, ts));
        }

        return bars;
    }

    private static string BuyThenSellDocument(string marketKey, decimal buyQuantity, decimal sellQuantity, bool reduceOnly)
    {
        string buyQty = buyQuantity.ToString(CultureInfo.InvariantCulture);
        string sellQty = sellQuantity.ToString(CultureInfo.InvariantCulture);
        return $$"""
        {
          "schemaVersion": "2.0",
          "id": "buy-then-sell",
          "name": "Buy on bar 1 then sell on bar 3",
          "instruments": [ { "ref": "primary", "marketKey": "{{marketKey}}" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "entryClock", "type": "flow.timer", "params": { "everyBars": 100, "fireImmediately": true } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "onlyWhenFlat": true, "sizing": { "mode": "fixed", "value": "{{buyQty}}" } } },
            { "id": "waitExit", "type": "flow.delay", "params": { "bars": 2 } },
            { "id": "sell", "type": "act.order", "params": { "side": "sell", "orderType": "market", "onlyWhenFlat": false, "reduceOnly": {{(reduceOnly ? "true" : "false")}}, "sizing": { "mode": "fixed", "value": "{{sellQty}}" } } }
          ],
          "edges": [
            { "from": "entryClock:tick", "to": "buy:trigger" },
            { "from": "buy:filled", "to": "waitExit:in" },
            { "from": "waitExit:out", "to": "sell:trigger" }
          ]
        }
        """;
    }

    private static (Position Position, decimal NetPosition) Run(Instrument instrument, AccountType accountType, decimal startingUsdt, decimal leverage, decimal buyQuantity, decimal sellQuantity, bool reduceOnly)
    {
        StrategyDocument document = DocumentJson.Deserialize(BuyThenSellDocument(instrument.Id.ToString(), buyQuantity, sellQuantity, reduceOnly));
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        CandleSeries series = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "sizing-affordability" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = accountType,
            StartingBalances = [new Money(startingUsdt, Currencies.USDT)],
            DefaultLeverage = leverage,
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        });
        engine.AddData(FlatBars(instrument, series, price: 50_000m, count: 10).Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        Position position = Assert.Single(engine.TradingRuntime.Cache.Positions());
        return (position, engine.TradingRuntime.Portfolio.NetPosition(instrument.Id));
    }

    [Fact]
    public void Spot_sell_order_is_sized_against_base_balance_not_leftover_quote_balance()
    {
        // Account starts with 10,000 USDT. Buying 0.19 BTC at 50,000 spends 9,500 USDT, leaving 500 USDT free and
        // 0.19 BTC free. Selling 0.19 BTC sells base currency and must not be truncated by the 500 USDT quote balance.
        (Position position, decimal net) = Run(Fixtures.BtcUsdt(), AccountType.Cash, startingUsdt: 10_000m, leverage: 1m, buyQuantity: 0.19m, sellQuantity: 0.19m, reduceOnly: false);

        Assert.True(position.IsClosed, $"expected spot sell to close the 0.19 BTC position, but {position.Quantity} remains open");
        Assert.Equal(0m, net);
        Assert.Equal(0.19m, position.PeakQuantity.Value);
    }

    [Fact]
    public void Spot_sell_order_larger_than_held_base_balance_is_capped_to_free_base()
    {
        // Requesting 0.50 BTC sell while holding 0.19 BTC caps cleanly to the 0.19 BTC free base balance.
        (Position position, decimal net) = Run(Fixtures.BtcUsdt(), AccountType.Cash, startingUsdt: 10_000m, leverage: 1m, buyQuantity: 0.19m, sellQuantity: 0.50m, reduceOnly: false);

        Assert.True(position.IsClosed, $"expected capped spot sell to close the 0.19 BTC position, but {position.Quantity} remains open");
        Assert.Equal(0m, net);
        Assert.Equal(0.19m, position.PeakQuantity.Value);
    }

    [Fact]
    public void Margin_reduce_only_exit_order_is_not_truncated_by_remaining_free_margin()
    {
        // 1,000 USDT at 10x leverage buys 0.19 BTC at 50,000 (9,500 notional, 950 locked margin, 50 free margin).
        // A reduce-only sell of 0.19 BTC releases margin rather than consuming it and must close the full position.
        (Position position, decimal net) = Run(Perp(), AccountType.Margin, startingUsdt: 1_000m, leverage: 10m, buyQuantity: 0.19m, sellQuantity: 0.19m, reduceOnly: true);

        Assert.True(position.IsClosed, $"expected reduce-only sell to close the 0.19 BTC position, but {position.Quantity} remains open");
        Assert.Equal(0m, net);
        Assert.Equal(0.19m, position.PeakQuantity.Value);
    }

    [Fact]
    public void Margin_closing_order_without_reduce_only_is_not_truncated_by_remaining_free_margin()
    {
        // Same 10x margin setup with reduceOnly=false: a sell of 0.19 BTC against a 0.19 BTC long still reduces the
        // position to flat without requiring additional margin.
        (Position position, decimal net) = Run(Perp(), AccountType.Margin, startingUsdt: 1_000m, leverage: 10m, buyQuantity: 0.19m, sellQuantity: 0.19m, reduceOnly: false);

        Assert.True(position.IsClosed, $"expected closing sell to flatten the 0.19 BTC position, but {position.Quantity} remains open");
        Assert.Equal(0m, net);
        Assert.Equal(0.19m, position.PeakQuantity.Value);
    }
}
