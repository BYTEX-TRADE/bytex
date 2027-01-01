using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Indicators;
using Xunit;

namespace Bytex.Documents.Tests;

// What TRIX reads is checked in Bytex.Indicators.Tests. This checks that a document gets the same number, and no number
// while the indicator has none: a zero from the warm-up would look like "no momentum" to a condition.
public sealed class TrixNodeTests
{
    private const int Period = 5;

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static IReadOnlyDictionary<string, object?> LastValuesAfter(int bars)
    {
        StrategyDocument document = new()
        {
            Id = "trix",
            Name = "Long while TRIX is above zero",
            Instruments = [new InstrumentRef { Ref = "primary", MarketKey = Fixtures.BtcUsdt().Id.Value }],
            CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
            Nodes =
            [
                new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
                new NodeDef { Id = "trix", Type = "ind.trix", Params = Json($$"""{ "period": {{Period}} }""") },
                new NodeDef { Id = "rising", Type = "cond.compare", Params = Json("""{ "op": "gt", "value": "0" }""") },
                new NodeDef { Id = "entry", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true }""") },
            ],
            Edges =
            [
                new EdgeDef { From = "bars:bars", To = "trix:bars" },
                new EdgeDef { From = "trix:value", To = "rising:a" },
                new EdgeDef { From = "rising:out", To = "entry:trigger" },
            ],
        };

        return Fixtures.RunBacktest(document, bars).Strategy.LastValues;
    }

    [Theory]
    [InlineData(Period, false)]
    [InlineData(Period + 1, true)]
    [InlineData(200, true)]
    public void A_document_reads_the_indicator_and_gets_nothing_until_it_is_ready(int bars, bool ready)
    {
        Instrument market = Fixtures.BtcUsdt();
        Trix trix = new(Period);
        foreach (Bar bar in Fixtures.RandomWalkBars(market, Fixtures.MinuteBars(market), bars)) { trix.Update(bar); }

        IReadOnlyDictionary<string, object?> values = LastValuesAfter(bars);

        Assert.Equal(ready, values["trix:ready"]);
        Assert.Equal(ready ? trix.Value : null, values.GetValueOrDefault("trix:value"));
    }

    [Fact]
    public void It_has_the_default_period_of_the_indicator_and_is_drawn_in_percent()
    {
        NodeTypeDescriptor node = NodeCatalog.Default.Find("ind.trix")!;

        Assert.Equal("15", node.Param("period")!.Default);
        Assert.Equal(PortUnit.Percent, node.Output("value")!.Unit);
    }
}
