using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: a venue whose mark arrives as mark candles triggers mark-price stops on them (#3694), so the document's own
// view of the mark has to come from the same candles. A data.markPrice node that reads only mark ticks stays silent
// for the whole run while the venue it trades on is acting on a mark every minute.
public sealed class MarkPriceCandleTests
{
    private const decimal Premium = 7.3m;

    private static CryptoPerpetual Perp() => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("BTCUSDT-PERP"), Fixtures.Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 1,
        SizePrecision = 3,
        PriceIncrement = new Price(0.1m, 1),
        SizeIncrement = new Quantity(0.001m, 3),
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
    });

    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "mark-candles",
          "name": "Read the mark",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT-PERP" } ],
          "candleSeriesDefinitions": [
            { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" },
            { "ref": "markBars", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "mark", "source": "provider" }
          ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "marks", "type": "data.bars", "params": { "candleSeries": "markBars" } },
            { "id": "avg", "type": "ind.ema", "params": { "period": 3 } },
            { "id": "gate", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "onlyWhenFlat": true, "sizing": { "mode": "fixed", "value": "0.01" } } },
            { "id": "mark", "type": "data.markPrice", "params": { "instrument": "primary" } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "avg:bars" },
            { "from": "avg:value", "to": "gate:a" },
            { "from": "gate:out", "to": "buy:trigger" }
          ]
        }
        """;

    [Fact]
    public void Mark_price_node_reads_the_mark_candles_the_venue_reads()
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument traded = Perp();
        CandleSeries last = Fixtures.MinuteBars(traded);
        CandleSeries mark = new(traded.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Mark));
        IReadOnlyList<Bar> lastBars = Fixtures.RandomWalkBars(traded, last, 40);
        List<IData> data = new();
        HashSet<decimal> markCloses = new();
        foreach (Bar bar in lastBars)
        {
            Price close = traded.MakePrice(bar.Close.Value + Premium);
            markCloses.Add(close.Value);
            data.Add(new Bar(mark, close, close, close, close, traded.MakeQuantity(0m), bar.EventTime, bar.CreatedTime));
            data.Add(bar);
        }

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "mark-candles" });
        engine.AddInstrument(traded);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(10_000m, Currencies.USDT)],
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        });
        engine.AddData(data);
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();

        Assert.True(strategy.LastValues.TryGetValue("mark:mark", out object? value), "data.markPrice published no mark although the run carried a mark candle every minute");
        Assert.Contains(Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture), markCloses);
    }
}
