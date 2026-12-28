using System.Net;
using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Bytex.Examples.AssetFeed;

namespace Bytex.Documents.Tests;

// The AssetFeed example: the download against recorded-shape answers with invented numbers, and the node through a real
// backtest. No network and no key.
public sealed class AssetFeedExampleTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public void Dispose() => File.Delete(_file);

    private static NodeCatalog Catalog() => NodeCatalogComposer.Compose([new AssetFeedPlugin()]);

    [Fact]
    public async Task The_download_asks_for_seven_days_of_both_kinds_with_the_key_in_the_header()
    {
        StubApi api = new(Series(Value(10, "700"), Value(11, "800")), Series(Value(10, "40"), Value(11, "null")));
        using HttpClient http = new(api);

        DailySeries series = await AssetFeedDownload.FetchAsync(http, "test-key", "forex", "EUR-USD");

        Assert.Equal(
            [
                "https://api.assetfeed.com/api/v2/get_chart_data?class=forex&identifier=EUR-USD&kind=mentions&days=7",
                "https://api.assetfeed.com/api/v2/get_chart_data?class=forex&identifier=EUR-USD&kind=index&days=7",
            ],
            api.Urls);
        Assert.All(api.Keys, key => Assert.Equal("Bearer test-key", key));
        Assert.Equal(
            [new DailyPoint(new DateOnly(2025, 1, 10), 700m, 40m), new DailyPoint(new DateOnly(2025, 1, 11), 800m, null)],
            series.Series);
    }

    [Fact]
    public async Task An_asset_without_an_index_keeps_its_mentions()
    {
        using HttpClient http = new(new StubApi(Series(Value(10, "700")), index: null));

        DailySeries series = await AssetFeedDownload.FetchAsync(http, "test-key", "commodity", "gold");

        Assert.Equal([new DailyPoint(new DateOnly(2025, 1, 10), 700m, null)], series.Series);
    }

    [Fact]
    public async Task A_refused_request_is_reported_with_its_status_and_not_the_key()
    {
        using HttpClient http = new(new StubApi(mentions: null, index: null));

        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(
            () => AssetFeedDownload.FetchAsync(http, "test-key", "crypto", "nothing"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, error.StatusCode);
        Assert.DoesNotContain("test-key", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(401, "{\"success\":false,\"error\":{\"code\":\"invalid_api_key\",\"message\":\"Invalid or revoked API key.\"}}", "Invalid or revoked API key.")]
    [InlineData(429, "{\"success\":false,\"error\":{\"code\":\"credits_exhausted\",\"message\":\"You've used all your credits for this period.\"}}", "used all your credits")]
    [InlineData(429, "{\"success\":false,\"error\":{\"code\":\"rate_limited\",\"message\":\"Hourly request limit reached.\"}}", "Hourly request limit reached.")]
    [InlineData(403, "{\"success\":false,\"error\":{\"code\":\"tier_restricted\",\"message\":\"Your plan includes up to 7 days of history; you asked for 30.\"}}", "up to 7 days")]
    [InlineData(401, "", "the API key was not accepted")]
    [InlineData(429, "<html>slow down</html>", "no requests left")]
    [InlineData(403, "{\"error\":\"account_blocked\"}", "the request was not accepted")]
    public async Task A_refusal_says_why(int status, string body, string expected)
    {
        using HttpClient http = new(new RefusingApi((HttpStatusCode)status, body));

        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(
            () => AssetFeedDownload.FetchAsync(http, "test-key", "crypto", "bitcoin"));

        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.Contains($"HTTP {status}", error.Message, StringComparison.Ordinal);
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("test-key", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_longer_window_is_asked_for_when_given()
    {
        StubApi api = new(Series(Value(10, "700")), Series(Value(10, "40")));
        using HttpClient http = new(api);

        await AssetFeedDownload.FetchAsync(http, "test-key", "stock", "AAPL", days: 30);

        Assert.All(api.Urls, url => Assert.EndsWith("&days=30", url, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<html>maintenance</html>")]
    [InlineData("{\"success\":true,\"data\":{\"ser")]
    [InlineData("[1]")]
    [InlineData("{\"success\":false}")]
    [InlineData("{\"data\":{\"series\":7}}")]
    [InlineData("{\"data\":{\"series\":[{\"date\":\"2025-01-10\"}]}}")]
    [InlineData("{\"data\":{\"series\":[{\"date\":5,\"value\":1}]}}")]
    [InlineData("{\"data\":{\"series\":[{\"date\":\"soon\",\"value\":1}]}}")]
    [InlineData("{\"data\":{\"series\":[{\"date\":\"2025-01-10\",\"value\":\"7\"}]}}")]
    [InlineData("{\"data\":{\"series\":[{\"date\":\"2025-01-10\",\"value\":1e400}]}}")]
    public async Task An_answer_that_cannot_be_read_is_reported_as_invalid_data(string body)
    {
        using HttpClient http = new(new StubApi(body, index: null));

        await Assert.ThrowsAsync<InvalidDataException>(
            () => AssetFeedDownload.FetchAsync(http, "test-key", "crypto", "bitcoin"));
    }

    [Fact]
    public void A_bar_reads_the_day_two_before_it_and_a_null_is_not_zero()
    {
        // Seven days ending 8 January. The 4th has no sentiment, and the 9th is past the file.
        Write(
            Point(2, 100, 10), Point(3, 200, 20), Point(4, 300, null), Point(5, 400, 40),
            Point(6, 500, 50), Point(7, 600, 60), Point(8, 700, 70));

        Assert.Null(LastValues(endDay: 3).Mood);
        Assert.Equal((100m, 10m), LastValues(endDay: 4));
        Assert.Equal((300m, null), LastValues(endDay: 6));
        Assert.Equal((700m, 70m), LastValues(endDay: 10));
        Assert.Equal((null, null), LastValues(endDay: 11));
    }

    [Theory]
    [InlineData("gt")]
    [InlineData("lt")]
    public void A_day_without_sentiment_places_no_order_either_way(string op)
    {
        Write(Point(2, 100, null), Point(3, 200, null));

        StrategyDocument document = Document(d => d["nodes"]![2]!["params"]!["op"] = op);
        (BacktestResult result, _) = Run(document, firstDay: 4, hours: 47);

        Assert.Empty(result.Fills);
    }

    [Fact]
    public void The_example_document_reaches_a_fill_only_when_sentiment_is_above_the_level()
    {
        Write(Point(2, 100, 30), Point(3, 200, 80));

        // Bars of the 4th see the 2nd (30), bars of the 5th see the 3rd (80).
        (BacktestResult below, _) = Run(Document(), firstDay: 4, hours: 23);
        (BacktestResult above, DocumentStrategy strategy) = Run(Document(), firstDay: 4, hours: 47);

        Assert.Empty(below.Fills);
        Assert.NotEmpty(above.Fills);
        Assert.All(
            strategy.Decisions.Where(d => d.Kind == "order" && d.NodeId == "buy"),
            d => Assert.Equal(5, d.EventTime.ToDateTimeUtc().Day));
    }

    [Fact]
    public void The_example_document_needs_the_plugin()
    {
        ValidationReport with = new DocumentValidator(Catalog()).Validate(Document());
        ValidationReport without = new DocumentValidator(NodeCatalog.Default).Validate(Document());

        Assert.True(with.IsValid, string.Join("; ", with.Findings.Select(f => f.Code + " " + f.Message)));
        Assert.Contains(without.Blocks, b => b.Code == Codes.NodeProviderMissing);
    }

    private static string Value(int day, string value) => $$"""{"date":"2025-01-{{day:00}}","value":{{value}}}""";

    private static string Series(params string[] points) =>
        $$"""{"success":true,"data":{"series":[{{string.Join(',', points)}}]},"meta":null}""";

    private static DailyPoint Point(int day, decimal? mentions, decimal? mood) => new(new DateOnly(2025, 1, day), mentions, mood);

    private void Write(params DailyPoint[] points) => File.WriteAllText(_file, new DailySeries("crypto", "bitcoin", points).ToJson());

    private StrategyDocument Document(Action<JsonNode>? change = null)
    {
        JsonNode json = JsonNode.Parse(AssetFeedPlugin.ExampleDocumentJson())!;
        json["nodes"]![1]!["params"]!["file"] = _file;
        change?.Invoke(json);
        return DocumentJson.Deserialize(json.ToJsonString());
    }

    /// <summary>What the node published on the last bar of a run that ends at 23:00 on <paramref name="endDay"/>.</summary>
    private (decimal? Mentions, decimal? Mood) LastValues(int endDay)
    {
        (_, DocumentStrategy strategy) = Run(Document(), firstDay: endDay, hours: 23);

        return (strategy.LastValues.GetValueOrDefault("daily:mentions") as decimal?,
            strategy.LastValues.GetValueOrDefault("daily:mood") as decimal?);
    }

    /// <summary>Flat hourly bars closing from 01:00 on <paramref name="firstDay"/> January 2025.</summary>
    private static (BacktestResult Result, DocumentStrategy Strategy) Run(StrategyDocument document, int firstDay, int hours)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries candles = new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
        UnixNanos start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, firstDay, 0, 0, 0, TimeSpan.Zero));
        Price price = instrument.MakePrice(50_000m);

        IEnumerable<IData> bars = Enumerable.Range(1, hours).Select(hour =>
        {
            UnixNanos at = start.AddNanos(candles.Spec.IntervalNanos * hour);
            return (IData)new Bar(candles, price, price, price, price, instrument.MakeQuantity(1m), at, at);
        });

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "assetfeed" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(bars.ToList());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") }, Catalog());
        engine.AddStrategy(strategy);
        engine.Run();
        return (engine.GetResult(), strategy);
    }

    private sealed class RefusingApi(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }

    /// <summary>Answers by the <c>kind</c> in the query; a null answer is a 422.</summary>
    private sealed class StubApi(string? mentions, string? index) : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];

        public List<string> Keys { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Urls.Add(request.RequestUri!.AbsoluteUri);
            Keys.Add(request.Headers.Authorization!.ToString());

            string? body = request.RequestUri.Query.Contains("kind=mentions", StringComparison.Ordinal) ? mentions : index;
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
