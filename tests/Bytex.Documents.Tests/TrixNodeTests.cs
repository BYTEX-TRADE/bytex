using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Bytex.Indicators;

namespace Bytex.Documents.Tests;

// A document reads TRIX through ind.trix. These runs check that a strategy sees the number the indicator gives, and
// that it sees nothing while the indicator has no value yet.
public class TrixNodeTests
{
    private const int Period = 5;

    [Fact]
    public void A_document_gets_no_value_until_the_input_after_the_period()
    {
        DocumentStrategy warming = Fixtures.RunBacktest(Document(), bars: Period).Strategy;
        Assert.Equal(false, warming.LastValues["trix:ready"]);
        Assert.False(warming.LastValues.ContainsKey("trix:value"));
        Assert.Equal(Period + 1, Assert.Single(warming.Warmup).Needed);

        DocumentStrategy first = Fixtures.RunBacktest(Document(), bars: Period + 1).Strategy;
        Assert.Equal(true, first.LastValues["trix:ready"]);
        Assert.Equal(Expected(Period + 1), first.LastValues["trix:value"]);
    }

    [Theory]
    [InlineData(25)]
    [InlineData(300)]
    public void A_document_sees_the_same_value_as_the_indicator(int bars)
    {
        DocumentStrategy strategy = Fixtures.RunBacktest(Document(), bars: bars).Strategy;

        Assert.Equal(Expected(bars), strategy.LastValues["trix:value"]);
    }

    private static object Expected(int bars)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        Trix trix = new(Period);
        foreach (Bar bar in Fixtures.RandomWalkBars(instrument, Fixtures.MinuteBars(instrument), bars))
        {
            trix.Update(bar);
        }

        Assert.True(trix.IsInitialized);
        return trix.Value;
    }

    // Buys while TRIX is above zero.
    private static StrategyDocument Document()
    {
        StrategyDocument document = DocumentJson.Deserialize("""
            {
              "schemaVersion": "2.0",
              "id": "trix-above-zero",
              "name": "TRIX above zero",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "trix", "type": "ind.trix", "params": { "period": 5 } },
                { "id": "rising", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } }
              ],
              "edges": [
                { "from": "bars:bars", "to": "trix:bars" },
                { "from": "trix:value", "to": "rising:a" },
                { "from": "rising:out", "to": "buy:trigger" }
              ]
            }
            """);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));
        return document;
    }
}
