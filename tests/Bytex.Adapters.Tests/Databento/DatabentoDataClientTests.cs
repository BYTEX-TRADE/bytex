using System.Globalization;
using Bytex.Adapters.Databento;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Common;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Databento;

// Why: this vendor's own client always asks for DBN, its binary format, compressed with zstd. This adapter asks for
// CSV instead, and that is a decision rather than a shortcut: a binary layout would have to be inferred field by
// field here, and a decoder that is subtly wrong reads a plausible price out of the wrong bytes rather than failing.
// The column names it reads were taken from the vendor's own format library - `bid_px_00` and the rest, including
// the two-digit level suffix - and the one thing no column name says is that **every price is a fixed-point integer
// of billionths**. Read as a decimal it is wrong by nine orders of magnitude, in the direction that looks like a
// very cheap instrument rather than like an error.
public sealed partial class DatabentoDataClientTests
{
    private static readonly MarketKey _instrument = MarketKey.Parse("bx-market:v2/DATABENTO/ESZ4");

    private const string TradesCsv =
        "ts_recv,ts_event,rtype,publisher_id,instrument_id,action,side,depth,price,size,flags,ts_in_delta,sequence\n" +
        "1704067200500000000,1704067200000000000,0,1,42,T,B,0,4750250000000,3,0,0,1001\n" +
        "1704067201500000000,1704067201000000000,0,1,42,T,A,0,4750500000000,1,0,0,1002\n" +
        "1704067202500000000,1704067202000000000,0,1,42,T,N,0,4750750000000,2,0,0,1003\n";

    private const string QuotesCsv =
        "ts_recv,ts_event,rtype,publisher_id,instrument_id,action,side,depth,price,size,flags,ts_in_delta,sequence," +
        "bid_px_00,ask_px_00,bid_sz_00,ask_sz_00,bid_ct_00,ask_ct_00\n" +
        "1704067200500000000,1704067200000000000,1,1,42,A,B,0,0,0,0,0,2001,4750000000000,4750250000000,5,7,2,3\n";

    private const string BarsCsv =
        "ts_event,rtype,publisher_id,instrument_id,open,high,low,close,volume\n" +
        "1704067200000000000,34,1,42,4750000000000,4752000000000,4749000000000,4751000000000,1234\n";

    [Fact]
    public async Task History_includes_the_close_at_start_and_excludes_a_forming_bar()
    {
        const long start = 1_704_067_260_000_000_000;
        long forming = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * UnixNanos.NanosPerMillisecond;
        string csv = BarsCsv + FormattableString.Invariant($"{forming},34,1,42,4750000000000,4752000000000,4749000000000,4751000000000,1234\n");
        await using LoopbackServer server = new(new Routes().On("POST", "/v0/timeseries.get_range", csv).Handle);
        var series = new CandleSeries(_instrument, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        var bars = await DatabentoHistory.FetchBarsAsync(Future(), series, "ESZ4", "GLBX.MDP3", new UnixNanos(start),
            apiKey: "test-key", baseUrl: server.HttpBase);
        Assert.Equal(start, Assert.Single(bars).EventTime.Value);
        Assert.Contains("start=1704067200000000000", Assert.Single(server.Requests).Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PriceType.Bid)]
    [InlineData(PriceType.Ask)]
    [InlineData(PriceType.Mid)]
    [InlineData(PriceType.Mark)]
    public void Trade_schema_rejects_non_trade_series(PriceType type)
    {
        var series = new CandleSeries(_instrument, new SamplingRule(1, SamplingMethod.Minute, type));
        Assert.Throws<InvalidOperationException>(() => DatabentoDataClient.SchemaFor(series));
    }

    [Fact]
    public async Task Undefined_prices_skip_only_unusable_rows()
    {
        const string sentinel = "9223372036854775807";
        await using LoopbackServer server = new(new Routes().On("POST", "/v0/timeseries.get_range", r =>
        {
            string csv = r.Body.Contains("trades", StringComparison.Ordinal)
                ? TradesCsv.Replace("4750250000000", sentinel, StringComparison.Ordinal)
                : r.Body.Contains("mbp-1", StringComparison.Ordinal)
                    ? QuotesCsv.Replace("4750000000000", sentinel, StringComparison.Ordinal)
                    : BarsCsv.Replace("4752000000000", sentinel, StringComparison.Ordinal);
            return StubResponse.Json(csv);
        }).Handle);
        var (runtime, client) = Client(server);
        using var owner = runtime;
        try
        {
            var series = new CandleSeries(_instrument, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
            var start = new UnixNanos(1);
            var end = new UnixNanos(1_710_000_000_000_000_000);
            Assert.Equal(2, (await client.LoadTradesAsync(_instrument, "ESZ4", start, end)).Count);
            Assert.Empty(await client.LoadQuotesAsync(_instrument, "ESZ4", start, end));
            Assert.Empty(await client.LoadBarsAsync(series, "ESZ4", start, end));
            Assert.Empty(await DatabentoHistory.FetchBarsAsync(Future(), series, "ESZ4", "GLBX.MDP3", start, end,
                apiKey: "test-key", baseUrl: server.HttpBase));
        }
        finally
        {
            client.Dispose();
        }
    }

    // The vendor's `start` and `end` "filter on ts_recv if it exists in the schema", start inclusive and end
    // exclusive, and trades and mbp-1 rows carry one. A requester's window is in event time, which is earlier.
    private static StubResponse ByReceiveTime(RecordedRequest request, string header, params (long Received, string Row)[] rows)
    {
        long Bound(string name) => long.Parse(
            request.Body.Split('&').Single(p => p.StartsWith(name + "=", StringComparison.Ordinal))[(name.Length + 1)..],
            CultureInfo.InvariantCulture);
        long start = Bound("start");
        long end = Bound("end");
        return StubResponse.Json(header + string.Concat(rows.Where(r => r.Received >= start && r.Received < end).Select(r => r.Row)));
    }

    private const long WindowStart = 1_704_067_200_000_000_000;
    private const long WindowEnd = WindowStart + UnixNanos.NanosPerSecond;

    private static async Task<DataResponse> RequestWindowAsync(LoopbackServer server, bool quotes)
    {
        var (owner, client) = Client(server);
        using var runtime = owner;
        try
        {
            runtime.TradingRuntime.MarketDataService.RegisterClient(client);
            RuntimeModuleId requester = new("data-requester");
            TaskCompletionSource<DataResponse> reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
            runtime.TradingRuntime.MessageBus.Subscribe(Topics.DataResponses(requester), value => reply.TrySetResult((DataResponse)value));
            UnixNanos start = new(WindowStart);
            UnixNanos end = new(WindowEnd);
            RequestCommand request = quotes
                ? new RequestQuoteTicks(_instrument, start, end, null, client.ClientId, Guid.NewGuid(), runtime.Clock.Timestamp) { Requester = requester }
                : new RequestTradeTicks(_instrument, start, end, null, client.ClientId, Guid.NewGuid(), runtime.Clock.Timestamp) { Requester = requester };
            runtime.TradingRuntime.MessageBus.Send(Endpoints.MarketDataServiceRequest, request);
            return await reply.Task.WaitAsync(Wait.Timeout);
        }
        finally
        {
            client.Dispose();
        }
    }

    private static (long Received, string Row) TickRow(bool quotes, long happened, long received) =>
        (received, quotes
            ? FormattableString.Invariant($"{received},{happened},4750000000000,4750250000000,5,7\n")
            : FormattableString.Invariant($"{received},{happened},4750250000000,3,B,1\n"));

    private static StubResponse Ticks(RecordedRequest request, bool quotes, params (long Received, string Row)[] rows) =>
        ByReceiveTime(request, quotes
            ? "ts_recv,ts_event,bid_px_00,ask_px_00,bid_sz_00,ask_sz_00\n"
            : "ts_recv,ts_event,price,size,side,sequence\n", rows);

    [Theory]
    // Happened just before the end and reached the vendor after it.
    [InlineData(false, WindowEnd - 200_000, WindowEnd + 150_000)]
    [InlineData(true, WindowEnd - 200_000, WindowEnd + 150_000)]
    // Happened at the inclusive end: a bound one nanosecond later does not reach the time it arrived.
    [InlineData(false, WindowEnd, WindowEnd + 150_000)]
    // The two clocks differ, and here the vendor's runs behind the venue's.
    [InlineData(false, WindowStart + 100_000, WindowStart - 50_000)]
    [InlineData(true, WindowStart + 100_000, WindowStart - 50_000)]
    public async Task A_tick_inside_the_window_by_event_time_is_returned_wherever_it_was_captured(bool quotes, long happened, long received)
    {
        await using LoopbackServer server = new(new Routes().On("POST", "/v0/timeseries.get_range", r => Ticks(r, quotes,
            TickRow(quotes, WindowStart - 300_000, WindowStart - 100_000),
            TickRow(quotes, happened, received),
            TickRow(quotes, WindowEnd + 100_000, WindowEnd + 300_000))).Handle);

        DataResponse response = await RequestWindowAsync(server, quotes);

        Assert.Null(response.Error);
        Assert.Equal(new UnixNanos(happened), Assert.Single(response.Data).EventTime);
    }

    [Theory]
    [InlineData(422)]
    [InlineData(206)]
    public async Task A_vendor_that_refuses_the_wider_window_is_asked_for_the_exact_one(int status)
    {
        await using LoopbackServer server = new(new Routes().On("POST", "/v0/timeseries.get_range", r =>
            r.Body.Contains(FormattableString.Invariant($"start={WindowStart}&"), StringComparison.Ordinal)
                ? Ticks(r, false, TickRow(false, WindowStart + 100_000, WindowStart + 200_000))
                : new StubResponse(status, "{\"detail\":\"outside the available range\"}")).Handle);

        DataResponse response = await RequestWindowAsync(server, quotes: false);

        Assert.Null(response.Error);
        Assert.Single(response.Data);
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task A_window_the_vendor_cannot_serve_is_still_an_error()
    {
        await using LoopbackServer server = new(new Routes()
            .On("POST", "/v0/timeseries.get_range", _ => new StubResponse(206, "ts_recv,ts_event\n")).Handle);

        DataResponse response = await RequestWindowAsync(server, quotes: false);

        Assert.Contains("206", response.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Partial_content_cannot_look_like_empty_history()
    {
        await using LoopbackServer server = new(new Routes()
            .On("POST", "/v0/timeseries.get_range", _ => new StubResponse(206, "ts_event,price\n")).Handle);
        var (runtime, client) = Client(server);
        using var owner = runtime;
        try
        {
            var error = await Assert.ThrowsAsync<Bytex.Live.Network.VenueHttpException>(
                () => client.LoadTradesAsync(_instrument, "missing", new UnixNanos(1), new UnixNanos(2)));
            Assert.Contains("206", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            client.Dispose();
        }
    }

    private static Instrument Future() => new CurrencyPair(new InstrumentSpec
    {
        Id = _instrument,
        RawSymbol = new Symbol("ESZ4"),
        AssetClass = AssetClass.Index,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USD,
        BaseCurrency = Currencies.USD,
        PricePrecision = 2,
        SizePrecision = 0,
        PriceIncrement = new Price(0.25m, 2),
        SizeIncrement = new Quantity(1m, 0),
    });

    private static (TestTradingRuntime TradingRuntime, DatabentoDataClient Client) Client(LoopbackServer server)
    {
        TestTradingRuntime tradingRuntime = new();
        tradingRuntime.TradingRuntime.Cache.AddInstrument(Future());
        DatabentoDataClient client = new(
            new ClientId("DATABENTO"),
            new DatabentoDataClientConfig { ApiKey = "test-key", BaseUrl = server.HttpBase.ToString().TrimEnd('/'), Dataset = "GLBX.MDP3" },
            tradingRuntime.Services);

        return (tradingRuntime, client);
    }

    [Fact]
    public async Task A_price_is_read_as_the_billionths_this_vendor_writes()
    {
        // 4,750,250,000,000 is 4750.25 and nothing in the number says so. This is the assertion that would fail if
        // anybody ever "simplified" the scale away.
        await using LoopbackServer server = new(new Routes()
            .On("POST", "/v0/timeseries.get_range", TradesCsv)
            .Handle);

        (_, DatabentoDataClient client) = Client(server);
        IReadOnlyList<TradeTick> trades = await client.LoadTradesAsync(_instrument, "ESZ4", new UnixNanos(1), new UnixNanos(2));

        Assert.Equal(3, trades.Count);
        Assert.Equal(4750.25m, trades[0].Price.Value);
        Assert.Equal(3m, trades[0].Size.Value);
        Assert.Equal(new UnixNanos(1704067200000000000), trades[0].EventTime);
        Assert.Equal(new UnixNanos(1704067200500000000), trades[0].CreatedTime);
    }

    [Fact]
    public async Task A_side_this_vendor_could_not_determine_stays_undetermined()
    {
        // It writes N when it does not know. Resolving that into a buy would invent an aggressor, and anything
        // counting buy volume would count it.
        await using LoopbackServer server = new(new Routes()
            .On("POST", "/v0/timeseries.get_range", TradesCsv)
            .Handle);

        (_, DatabentoDataClient client) = Client(server);
        IReadOnlyList<TradeTick> trades = await client.LoadTradesAsync(_instrument, "ESZ4", new UnixNanos(1), new UnixNanos(2));

        Assert.Equal(AggressorSide.Buyer, trades[0].Aggressor);
        Assert.Equal(AggressorSide.Seller, trades[1].Aggressor);
        Assert.Equal(AggressorSide.None, trades[2].Aggressor);
    }

    [Fact]
    public async Task A_quote_is_read_from_the_levelled_columns_this_vendor_writes()
    {
        // The two-digit level suffix is the vendor's own convention. A reader looking for `bid_px` finds nothing.
        await using LoopbackServer server = new(new Routes()
            .On("POST", "/v0/timeseries.get_range", QuotesCsv)
            .Handle);

        (_, DatabentoDataClient client) = Client(server);
        QuoteTick quote = Assert.Single(await client.LoadQuotesAsync(_instrument, "ESZ4", new UnixNanos(1), new UnixNanos(2)));

        Assert.Equal(4750.00m, quote.Bid.Value);
        Assert.Equal(4750.25m, quote.Ask.Value);
        Assert.Equal(5m, quote.BidSize.Value);
        Assert.Equal(7m, quote.AskSize.Value);
        Assert.Equal(new UnixNanos(1704067200000000000), quote.EventTime);
        Assert.Equal(new UnixNanos(1704067200500000000), quote.CreatedTime);
    }

    [Fact]
    public async Task Bars_carry_the_scale_too()
    {
        CandleSeries candleSeries = new CandleSeries(_instrument, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));

        await using LoopbackServer server = new(new Routes()
            .On("POST", "/v0/timeseries.get_range", BarsCsv)
            .Handle);

        (_, DatabentoDataClient client) = Client(server);
        Bar bar = Assert.Single(await client.LoadBarsAsync(candleSeries, "ESZ4", new UnixNanos(1), new UnixNanos(2)));

        Assert.Equal(4750.00m, bar.Open.Value);
        Assert.Equal(4752.00m, bar.High.Value);
        Assert.Equal(4749.00m, bar.Low.Value);
        Assert.Equal(4751.00m, bar.Close.Value);
        Assert.Equal(1234m, bar.Volume.Value);
        Assert.Equal(new UnixNanos(1704067260000000000), bar.EventTime);
        Assert.Equal(bar.EventTime, bar.CreatedTime);
    }

    [Theory]
    [InlineData("bx-sampling:v2/second/1/last", "ohlcv-1s")]
    [InlineData("bx-sampling:v2/minute/1/last", "ohlcv-1m")]
    [InlineData("bx-sampling:v2/hour/1/last", "ohlcv-1h")]
    [InlineData("bx-sampling:v2/day/1/last", "ohlcv-1d")]
    public void Each_aggregation_this_vendor_publishes_has_its_own_schema(string spec, string schema)
    {
        Assert.Equal(schema, DatabentoDataClient.SchemaFor(new CandleSeries(_instrument, SamplingRule.Parse(spec))));
    }

    [Fact]
    public void An_aggregation_this_vendor_does_not_publish_is_refused_rather_than_built_here()
    {
        // A five-minute bar is not a smaller ask than a one-minute one. Aggregating it here would hand back a bar
        // this adapter made, under the vendor's name, and nothing downstream could tell.
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => DatabentoDataClient.SchemaFor(new CandleSeries(_instrument, new SamplingRule(5, SamplingMethod.Minute, PriceType.Last))));

        Assert.Contains("never published", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_request_carries_the_parameters_this_vendor_names()
    {
        // Read from the vendor's own client rather than guessed. A wrong parameter name is answered with an error
        // about something else entirely, which is a long way to travel to find a typo.
        await using LoopbackServer server = new(new Routes()
            .On("POST", "/v0/timeseries.get_range", TradesCsv)
            .Handle);

        (_, DatabentoDataClient client) = Client(server);
        await client.LoadTradesAsync(_instrument, "ESZ4", new UnixNanos(10), new UnixNanos(20));

        RecordedRequest request = Assert.Single(server.RequestsTo("/v0/timeseries.get_range"));

        Assert.Contains("dataset=GLBX.MDP3", request.Body, StringComparison.Ordinal);
        Assert.Contains("schema=trades", request.Body, StringComparison.Ordinal);
        Assert.Contains("stype_in=raw_symbol", request.Body, StringComparison.Ordinal);
        Assert.Contains("encoding=csv", request.Body, StringComparison.Ordinal);
        Assert.Contains("compression=none", request.Body, StringComparison.Ordinal);
        Assert.Contains("start=10", request.Body, StringComparison.Ordinal);
        Assert.Contains("end=20", request.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dataset_nobody_named_is_refused_before_anything_is_asked()
    {
        // This vendor serves many datasets and assumes none. Picking one here would ask about instruments somebody
        // may not be entitled to and report the entitlement error as though it were theirs.
        await using LoopbackServer server = new(new Routes().On("POST", "/v0/timeseries.get_range", TradesCsv).Handle);
        TestTradingRuntime tradingRuntime = new();
        tradingRuntime.TradingRuntime.Cache.AddInstrument(Future());
        DatabentoDataClient client = new(
            new ClientId("DATABENTO"),
            new DatabentoDataClientConfig { ApiKey = "test-key", BaseUrl = server.HttpBase.ToString().TrimEnd('/') },
            tradingRuntime.Services);

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.LoadTradesAsync(_instrument, "ESZ4", new UnixNanos(1), new UnixNanos(2)));

        Assert.Contains("dataset", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task The_vendors_own_refusal_is_carried_through_rather_than_replaced()
    {
        // Its errors say which entitlement or dataset is the problem, and nothing this adapter could write would be
        // more use to the person reading it.
        await using LoopbackServer server = new(new Routes()
            .On("POST", "/v0/timeseries.get_range", _ => new StubResponse(403, "{\"detail\":\"no entitlement for GLBX.MDP3\"}"))
            .Handle);

        (_, DatabentoDataClient client) = Client(server);

        Exception failed = await Assert.ThrowsAnyAsync<Exception>(
            () => client.LoadTradesAsync(_instrument, "ESZ4", new UnixNanos(1), new UnixNanos(2)));

        Assert.Contains("no entitlement", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_column_is_refused_rather_than_defaulted()
    {
        // A zero price reads as data. The whole reason for asking in a named format is that a column either is there
        // or the request was not what was meant.
        await using LoopbackServer server = new(new Routes()
            .On("POST", "/v0/timeseries.get_range", "ts_recv,ts_event,side,size\n1,2,B,3\n")
            .Handle);

        (_, DatabentoDataClient client) = Client(server);

        FormatException refused = await Assert.ThrowsAsync<FormatException>(
            () => client.LoadTradesAsync(_instrument, "ESZ4", new UnixNanos(1), new UnixNanos(2)));

        Assert.Contains("price", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Proxy_route_csv_whitespace_and_connection_events_survive_a_round_trip()
    {
        await using LoopbackServer server = new(new Routes().On("POST", "/proxy/v0/timeseries.get_range",
            "\uFEFF" + TradesCsv + "\r\n  \r\n").Handle);
        using TestTradingRuntime runtime = new();
        runtime.TradingRuntime.Cache.AddInstrument(Future());
        DatabentoDataClient client = new(new ClientId("DATABENTO"),
            new DatabentoDataClientConfig { ApiKey = "fixture", BaseUrl = server.HttpBase + "/proxy", Dataset = "GLBX.MDP3" },
            runtime.Services);
        try
        {
            RecordingDataSink sink = new();
            client.AttachSink(sink);
            await client.ConnectAsync(CancellationToken.None);
            Assert.True(client.IsConnected);
            Assert.Equal("connected", await sink.NextConnectionEventAsync());
            var trades = await client.LoadTradesAsync(_instrument, "ESZ4", new UnixNanos(1), new UnixNanos(2));
            Assert.Equal(3, trades.Count);
            Assert.Equal(1704067200500000000L, trades[0].CreatedTime.Value);
            await client.DisconnectAsync(CancellationToken.None);
            Assert.False(client.IsConnected);
            Assert.StartsWith("disconnected", await sink.NextConnectionEventAsync(), StringComparison.Ordinal);
        }
        finally
        {
            client.Dispose();
        }
    }

    [Fact]
    public async Task Newest_bars_ask_for_a_bounded_range_before_the_end()
    {
        await using LoopbackServer server = new(_ => StubResponse.Json(BarsCsv));
        var series = new CandleSeries(_instrument, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        var bars = await DatabentoHistory.FetchBarsAsync(Future(), series, "ESZ4", "GLBX.MDP3",
            end: new UnixNanos(1_704_067_260_000_000_000), limit: 1, apiKey: "fixture", baseUrl: server.HttpBase);
        Assert.Single(bars);
        Assert.Contains("start=1704067140000000001", Assert.Single(server.Requests).Body, StringComparison.Ordinal);
    }
}
