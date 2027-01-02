using System.Text.Json;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: cond.time.window's days are described as "comma-separated weekday names". A day written as its name - monday,
// saturday - has to count as that day; read as no day at all, the window is silently never open and a strategy gated
// on it never trades, with nothing in the validation to say why.
public sealed class TimeWindowDaysTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static StrategyDocument Document(string days) => new()
    {
        Id = "time-window-days",
        Name = "Time window by weekday",
        Instruments = [new InstrumentRef { Ref = "primary", MarketKey = Fixtures.BtcUsdt().Id.Value }],
        CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
        Nodes =
        [
            new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
            new NodeDef { Id = "window", Type = "cond.time.window", Params = JsonSerializer.SerializeToElement(new { from = "00:00", to = "23:59", days }) },
            new NodeDef { Id = "entry", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } }""") },
        ],
        Edges = [new EdgeDef { From = "window:out", To = "entry:trigger" }],
    };

    // The random-walk bars start on 2025-01-01, a Wednesday, and the last of 50 one-minute bars closes at 00:50.
    [Theory]
    [InlineData("mon,tue,wed,thu,fri,sat,sun")]
    [InlineData("wed")]
    [InlineData("monday,tuesday,wednesday,thursday,friday,saturday,sunday")]
    [InlineData("Wednesday")]
    public void A_day_written_by_its_name_opens_the_window_on_that_day(string days)
    {
        StrategyDocument document = Document(days);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Blocks.Select(f => f.Code + " " + f.Message)));

        (_, DocumentStrategy strategy) = Fixtures.RunBacktest(document, bars: 50);

        Core.Model.Instruments.Instrument instrument = Fixtures.BtcUsdt();
        Core.Model.Data.Bar last = Fixtures.RandomWalkBars(instrument, Fixtures.MinuteBars(instrument), 50)[^1];
        Assert.Equal(DayOfWeek.Wednesday, last.EventTime.ToDateTimeOffset().UtcDateTime.DayOfWeek);
        Assert.Equal(true, strategy.LastValues["window:out"]);
    }

    [Fact]
    public void A_day_that_is_not_today_keeps_the_window_shut()
    {
        (_, DocumentStrategy strategy) = Fixtures.RunBacktest(Document("thursday,thu"), bars: 50);

        Assert.Equal(false, strategy.LastValues["window:out"]);
    }
}
