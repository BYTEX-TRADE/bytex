using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: ind.distance says how far a value sits from its reference, and its sign is what a condition reads: above the
// reference is positive, below it negative, in either unit. A reference below zero is ordinary - a MACD signal line,
// a spread between two prices - and the percentage must still point the same way as the absolute gap it scales.
public sealed class DistanceNodeTests
{
    private const string Subject = "distance";

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string Number(decimal d) => d.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The smallest strategy the validator accepts, with the distance node measuring between two fixed series. A
    /// pinned price can only be positive, so each series is a pinned 1 with a constant taken away, which lets either
    /// side sit below zero.
    /// </summary>
    private static StrategyDocument Document(string unit, decimal value, decimal reference) => new()
    {
        Id = "distance",
        Name = "Distance between two fixed series",
        Instruments = [new InstrumentRef { Ref = "primary", MarketKey = Fixtures.BtcUsdt().Id.Value }],
        CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
        Nodes =
        [
            new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
            new NodeDef { Id = "gate", Type = "cond.compare", Params = Json("""{ "op": "lt", "value": "0.3" }""") },
            new NodeDef { Id = "entry", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true }""") },
            new NodeDef { Id = "one", Type = "level.pinned", Params = Json("""{ "price": "1" }""") },
            new NodeDef { Id = "value", Type = "ind.math", Params = Json($$"""{ "op": "subtract", "value": "{{Number(1m - value)}}" }""") },
            new NodeDef { Id = "reference", Type = "ind.math", Params = Json($$"""{ "op": "subtract", "value": "{{Number(1m - reference)}}" }""") },
            new NodeDef { Id = Subject, Type = "ind.distance", Params = Json($$"""{ "unit": "{{unit}}" }""") },
        ],
        Edges =
        [
            new EdgeDef { From = "distance:value", To = "gate:a" },
            new EdgeDef { From = "gate:out", To = "entry:trigger" },
            new EdgeDef { From = "one:price", To = "value:a" },
            new EdgeDef { From = "one:price", To = "reference:a" },
            new EdgeDef { From = "value:value", To = Subject + ":value" },
            new EdgeDef { From = "reference:value", To = Subject + ":reference" },
        ],
    };

    private static decimal? Distance(string unit, decimal value, decimal reference)
    {
        StrategyDocument document = Document(unit, value, reference);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        (_, DocumentStrategy strategy) = Fixtures.RunBacktest(document, bars: 20);

        Assert.Equal(value, strategy.LastValues["value:value"]);
        Assert.Equal(reference, strategy.LastValues["reference:value"]);
        return strategy.LastValues.TryGetValue(Subject + ":value", out object? published)
            ? published switch { Price price => price.Value, decimal d => d, _ => null }
            : null;
    }

    [Theory]
    [InlineData(-1.99, -2, false)]
    [InlineData(-1.998, -2, true)]
    [InlineData(2.01, 2, false)]
    [InlineData(2.002, 2, true)]
    public void The_same_proximity_filter_works_above_either_reference(decimal value, decimal reference, bool closeEnough)
    {
        // The support-bounce example checks distance < 0.3% when above support.
        // A gap of 0.01 on a base of 2 is 0.5%, while a gap of 0.002 is 0.1%.
        var (result, strategy) = Fixtures.RunBacktest(Document("percent", value, reference), bars: 20);

        Assert.Equal(closeEnough, result.TotalOrders > 0);
        Assert.Equal(closeEnough, strategy.LastValues["gate:out"]);
    }

    // By hand: (value - reference) / |reference| x 100. -1 is 1 above -2, half of 2. -3 is 1 below it.
    [Theory]
    [InlineData(-1, -2, 50)]
    [InlineData(-3, -2, -50)]
    [InlineData(0.5, -2, 125)]
    public void A_reference_below_zero_keeps_the_sign_of_the_gap(decimal value, decimal reference, decimal expected)
        => Assert.Equal(expected, Distance("percent", value, reference));

    // The control: a positive reference, and the absolute unit, were right before and stay as they were.
    [Theory]
    [InlineData("percent", 105, 100, 5)]
    [InlineData("percent", 95, 100, -5)]
    [InlineData("absolute", -1, -2, 1)]
    [InlineData("absolute", -3, -2, -1)]
    public void A_positive_reference_and_the_absolute_unit_are_unchanged(string unit, decimal value, decimal reference, decimal expected)
        => Assert.Equal(expected, Distance(unit, value, reference));

    [Fact]
    public void A_reference_of_zero_still_reads_as_no_distance()
        => Assert.Equal(0m, Distance("percent", 0.5m, 0m));
}
