using Bytex.Backtest;
using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: a scale-out that leaves less than the instrument's minimum size behind leaves a position no order can close.
// Every later close of that remainder is under the minimum, so the policy denies it and the position stays open.
public sealed class ScaleOutMinimumTests
{
    private static readonly StrategyId Doc = new("Doc-001");

    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "scale-out-minimum",
          "name": "Take most of it off, then close the rest",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "avg", "type": "ind.ema", "params": { "period": 5 } },
            { "id": "on", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.02 }, "onlyWhenFlat": true } },
            { "id": "pos", "type": "data.position" },
            { "id": "first", "type": "cond.once" },
            { "id": "trim", "type": "act.scaleOut", "params": { "fraction": 60 } },
            { "id": "late", "type": "cond.compare", "params": { "op": "gt", "value": "20" } },
            { "id": "out", "type": "act.close" }
          ],
          "edges": [
            { "from": "bars:bars", "to": "avg:bars" },
            { "from": "avg:value", "to": "on:a" },
            { "from": "on:out", "to": "buy:trigger" },
            { "from": "pos:open", "to": "first:in" },
            { "from": "first:out", "to": "trim:trigger" },
            { "from": "pos:barsHeld", "to": "late:a" },
            { "from": "late:out", "to": "out:trigger" }
          ]
        }
        """;

    private static CurrencyPair Instrument() => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("BTCUSDT"), Fixtures.Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MinQuantity = new Quantity(0.01m, 3),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    [Fact]
    public void A_scale_out_never_leaves_a_remainder_below_the_minimum_size()
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        CurrencyPair instrument = Instrument();
        CandleSeries candleSeries = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "scale-out-minimum" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT)],
        });
        engine.AddData(Fixtures.RandomWalkBars(instrument, candleSeries, 60).Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = Doc });
        engine.AddStrategy(strategy);
        engine.Run();
        ICache cache = engine.TradingRuntime.Cache;

        Order trim = Assert.Single(cache.Orders(marketKey: instrument.Id, strategyId: Doc), o => o.Tags.Contains("node:trim"));
        Assert.Equal(OrderStatus.Filled, trim.Status);

        // 60% of 0.020 is 0.012, which leaves 0.008: under the 0.010 minimum, so nothing can close it afterwards.
        decimal left = 0.02m - trim.Quantity.Value;
        Assert.True(left == 0m || left >= instrument.MinQuantity!.Value.Value,
            $"the scale-out sold {trim.Quantity} and left {left}, below the minimum of {instrument.MinQuantity}");

        IEnumerable<string> denied = cache.Orders(marketKey: instrument.Id, strategyId: Doc)
            .SelectMany(o => o.Events.OfType<OrderDenied>()).Select(d => d.Reason);
        Assert.DoesNotContain(denied, r => r.StartsWith("QUANTITY_LESS_THAN_MIN", StringComparison.Ordinal));
    }
}
