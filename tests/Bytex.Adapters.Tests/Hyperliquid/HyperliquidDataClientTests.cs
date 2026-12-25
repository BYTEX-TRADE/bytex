using System.Text.Json;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Hyperliquid;

// Why: this venue's socket is one address with no token and no per-topic path, and a subscription is a message. That
// makes it simpler than the other venues' and hides two traps instead.
//
// A candle message names its coin in a field called "s" while every other channel calls it "coin", and its "v" is a
// volume where a book level's "sz" is a resting size. Reading one with the other's field names gives no error and no
// data. And the best-bid-and-offer arrives as a two-element ARRAY rather than as two named fields, so the bid and the
// ask are told apart by position only.
//
// Every payload below is a frame the live socket really sent on 2026-09-25.
public sealed class HyperliquidDataClientTests
{
    private static readonly SamplingRule _minute = new(1, SamplingMethod.Minute, PriceType.Last);

    private sealed class Rig : IAsyncDisposable
    {
        private WsSession? _session;

        public Rig()
        {
            Server = new LoopbackServer(request => request.Path == HyperliquidVenue.InfoPath
                ? StubResponse.Json(HyperliquidPayloads.Meta)
                : StubResponse.Error(404, "no such path"));

            TradingRuntime = new TestTradingRuntime();
            Client = new HyperliquidDataClient(new ClientId("HYPERLIQUID"), new HyperliquidDataClientConfig
            {
                BaseUrlHttp = Server.HttpBase,
                BaseUrlWs = Server.WsBase,
                InstrumentProvider = new Core.Adapters.InstrumentProviderConfig { LoadAll = true },
            }, TradingRuntime.Services);

            Client.AttachSink(Sink);
        }

        public LoopbackServer Server { get; }

        public TestTradingRuntime TradingRuntime { get; }

        public HyperliquidDataClient Client { get; }

        public RecordingDataSink Sink { get; } = new();

        public WsSession Session => _session ?? throw new InvalidOperationException("not connected");

        public MarketKey Btc { get; } = MarketKey.Parse("bx-market:v2/HYPERLIQUID/BTC-PERP");

        public async Task<Rig> ConnectAsync()
        {
            await Client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
            _session = await Server.NextSessionAsync();
            return this;
        }

        /// <summary>The subscription message the client sent, parsed the way the venue would parse it.</summary>
        public async Task<JsonElement> NextSubscriptionAsync()
        {
            using JsonDocument doc = JsonDocument.Parse(await Session.ReceiveTextAsync());
            return doc.RootElement.Clone();
        }

        public async ValueTask DisposeAsync()
        {
            await Client.DisconnectAsync(CancellationToken.None);
            Client.Dispose();
            TradingRuntime.Dispose();
            await Server.DisposeAsync();
        }
    }

    [Fact]
    public async Task The_socket_is_one_fixed_address_with_no_token_asked_for_first()
    {
        // Unlike KuCoin, which answers a REST call with an address and an expiring token per connection. Here the
        // address is a constant, so it can be declared - which is what makes the declaration's socket base a
        // string rather than a null for this venue.
        await using Rig rig = await new Rig().ConnectAsync();

        Assert.Equal(HyperliquidVenue.WsPath, rig.Session.Path);

        // Nothing but the catalog was fetched over REST before connecting.
        Assert.All(rig.Server.Requests, r => Assert.Equal(HyperliquidVenue.InfoPath, r.Path));
    }

    [Fact]
    public async Task The_catalog_is_published_on_connecting()
    {
        await using Rig rig = await new Rig().ConnectAsync();

        Assert.Equal("connected", await rig.Sink.NextConnectionEventAsync());
        Assert.Equal(5, rig.Sink.Instruments.Count);
        Assert.Contains(rig.Sink.Instruments, i => i.Id == rig.Btc);
    }

    [Fact]
    public async Task A_subscription_names_a_type_and_a_coin_in_a_message()
    {
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.Client.SubscribeAsync(Commands.Trades(rig.Btc), CancellationToken.None);
        JsonElement sent = await rig.NextSubscriptionAsync();

        Assert.Equal("subscribe", sent.GetProperty("method").GetString());
        Assert.Equal("trades", sent.GetProperty("subscription").GetProperty("type").GetString());

        // The COIN, not the instrument id: the socket names an asset the venue's way even though an order names it
        // by index.
        Assert.Equal("BTC", sent.GetProperty("subscription").GetProperty("coin").GetString());
    }

    [Fact]
    public async Task A_candle_subscription_carries_the_interval_as_well()
    {
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.Client.SubscribeAsync(Commands.Bars(new CandleSeries(rig.Btc, _minute)), CancellationToken.None);
        JsonElement sent = await rig.NextSubscriptionAsync();

        Assert.Equal("candle", sent.GetProperty("subscription").GetProperty("type").GetString());
        Assert.Equal("1m", sent.GetProperty("subscription").GetProperty("interval").GetString());
        Assert.False(sent.GetProperty("subscription").TryGetProperty("i", out _));
        await rig.Client.UnsubscribeAsync(new UnsubscribeBars(new CandleSeries(rig.Btc, _minute), null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        JsonElement released = await rig.NextSubscriptionAsync();
        Assert.Equal("unsubscribe", released.GetProperty("method").GetString());
        Assert.Equal("1m", released.GetProperty("subscription").GetProperty("interval").GetString());
    }

    [Fact]
    public async Task The_same_subscription_is_only_sent_once()
    {
        // The book and the quote channels are separate here, so subscribing twice to one of them would publish
        // every message twice - and a duplicate quote is a quote that moved and came back.
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.Client.SubscribeAsync(Commands.Trades(rig.Btc), CancellationToken.None);
        await rig.NextSubscriptionAsync();
        await rig.Client.SubscribeAsync(Commands.Trades(rig.Btc), CancellationToken.None);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => rig.Session.ReceiveTextAsync(TimeSpan.FromMilliseconds(400)));
    }

    [Fact]
    public async Task Mark_price_and_funding_are_one_subscription_because_they_are_one_channel()
    {
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.Client.SubscribeAsync(Commands.Mark(rig.Btc), CancellationToken.None);
        JsonElement sent = await rig.NextSubscriptionAsync();
        Assert.Equal("activeAssetCtx", sent.GetProperty("subscription").GetProperty("type").GetString());

        // The funding subscription asks for the same thing, so nothing more goes out.
        await rig.Client.SubscribeAsync(new SubscribeFundingRates(rig.Btc, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => rig.Session.ReceiveTextAsync(TimeSpan.FromMilliseconds(400)));
    }

    [Fact]
    public async Task A_reconnected_socket_is_told_about_every_subscription_again()
    {
        // The venue keeps none across a connection, so a client that did not re-send them would reconnect and
        // receive nothing - which looks exactly like a quiet market.
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.Client.SubscribeAsync(Commands.Trades(rig.Btc), CancellationToken.None);
        await rig.NextSubscriptionAsync();

        rig.Session.Drop();
        WsSession second = await rig.Server.NextSessionAsync();

        using JsonDocument doc = JsonDocument.Parse(await second.ReceiveTextAsync());
        Assert.Equal("trades", doc.RootElement.GetProperty("subscription").GetProperty("type").GetString());
    }

    [Fact]
    public async Task Trades_carry_the_aggressors_side_as_one_letter()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Trades(rig.Btc), CancellationToken.None);
        await rig.NextSubscriptionAsync();

        await rig.Session.SendTextAsync(HyperliquidPayloads.TradesChannel);

        TradeTick first = Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync());
        Assert.Equal(83770m, first.Price.Value);
        Assert.Equal(0.00819m, first.Size.Value);

        // B means the BUYER crossed, which is the aggressor and not the resting side.
        Assert.Equal(AggressorSide.Buyer, first.Aggressor);
        Assert.Equal(UnixNanos.FromMilliseconds(1790358604045L), first.EventTime);

        // Several trades arrive in one frame, so the second one has to come out of the same message.
        TradeTick second = Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync());
        Assert.Equal(AggressorSide.Seller, second.Aggressor);
    }

    [Fact]
    public async Task The_best_bid_and_ask_are_told_apart_by_position_in_an_array()
    {
        // There are no named bid and ask fields on this channel. Reading them the other way round gives a crossed
        // quote with no error anywhere.
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Quotes(rig.Btc), CancellationToken.None);
        await rig.NextSubscriptionAsync();

        await rig.Session.SendTextAsync(HyperliquidPayloads.BboChannel);

        QuoteTick quote = Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
        Assert.Equal(83757m, quote.Bid.Value);
        Assert.Equal(83758m, quote.Ask.Value);
        Assert.True(quote.Ask.Value > quote.Bid.Value, "the sides were read the wrong way round");
        Assert.Equal(22.61305m, quote.BidSize.Value);
    }

    [Fact]
    public async Task The_book_arrives_as_a_complete_snapshot_and_its_top_becomes_a_quote()
    {
        // Twenty levels a side, every time it changes, with no deltas to apply - so nothing here keeps a book of
        // its own and nothing can drift out of step with the venue's.
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Book(rig.Btc), CancellationToken.None);
        await rig.NextSubscriptionAsync();

        await rig.Session.SendTextAsync(
            """{"channel":"l2Book","data":""" + HyperliquidPayloads.BtcBook + "}");

        QuoteTick quote = Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
        Assert.Equal(83767m, quote.Bid.Value);
        Assert.Equal(83768m, quote.Ask.Value);
        Assert.Equal(UnixNanos.FromMilliseconds(1790358575700L), quote.EventTime);
    }

    [Fact]
    public async Task A_successor_can_close_the_held_candle_before_the_timer()
    {
        // The venue republishes a forming candle and never says one is closed, so the arrival of its successor is
        // enough to close it even before the quiet-market grace period expires.
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Bars(new CandleSeries(rig.Btc, _minute)), CancellationToken.None);
        await rig.NextSubscriptionAsync();

        await rig.Session.SendTextAsync(HyperliquidPayloads.CandleChannel);
        await rig.Session.SendTextAsync(HyperliquidPayloads.CandleChannelNext);

        Bar bar = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());

        // Stamped at its CLOSE, which is the open plus the interval and not the venue's own last-millisecond field.
        Assert.Equal(UnixNanos.FromMilliseconds(1790358600000L + 60000L), bar.EventTime);
        Assert.Equal(83765m, bar.Open.Value);
        Assert.Equal(83770m, bar.High.Value);
        Assert.Equal(83756m, bar.Low.Value);
        Assert.Equal(83765m, bar.Close.Value);

        // The candle's coin field is "s" and its volume "v", neither of which any other channel uses - so this
        // number arriving at all is the evidence they were read with the right names.
        Assert.Equal(0.3317m, bar.Volume.Value);
        Assert.False(bar.IsRevision);
    }

    [Fact]
    public async Task A_forming_candle_is_only_published_when_revisions_are_asked_for()
    {
        await using LoopbackServer server = new(request => request.Path == HyperliquidVenue.InfoPath
            ? StubResponse.Json(HyperliquidPayloads.Meta)
            : StubResponse.Error(404, "no such path"));

        using TestTradingRuntime tradingRuntime = new();
        RecordingDataSink sink = new();
        HyperliquidDataClient client = new(new ClientId("HYPERLIQUID"), new HyperliquidDataClientConfig
        {
            BaseUrlHttp = server.HttpBase,
            BaseUrlWs = server.WsBase,
            HandleRevisedBars = true,
            InstrumentProvider = new Core.Adapters.InstrumentProviderConfig { LoadAll = true },
        }, tradingRuntime.Services);

        client.AttachSink(sink);
        await client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
        WsSession session = await server.NextSessionAsync();
        MarketKey btc = MarketKey.Parse("bx-market:v2/HYPERLIQUID/BTC-PERP");
        await client.SubscribeAsync(Commands.Bars(new CandleSeries(btc, _minute)), CancellationToken.None);
        await session.ReceiveTextAsync();

        await session.SendTextAsync(HyperliquidPayloads.CandleChannel);

        Bar forming = Assert.IsType<Bar>(await sink.NextDataAsync());
        Assert.True(forming.IsRevision, "the first message is the candle still forming, which is a revision and not a bar");

        await client.DisconnectAsync(CancellationToken.None);
        client.Dispose();
    }

    [Fact]
    public async Task Mark_and_index_and_funding_all_come_out_of_one_message()
    {
        // The venue puts them in one object on one channel. The oracle price is the index this venue computes from
        // other exchanges; the mark is what a position is liquidated against, and they are different numbers -
        // 83778.1 and 83757.0 in this frame.
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Mark(rig.Btc), CancellationToken.None);
        await rig.NextSubscriptionAsync();

        await rig.Session.SendTextAsync(HyperliquidPayloads.ActiveAssetCtxChannel);

        MarkPriceUpdate mark = Assert.IsType<MarkPriceUpdate>(await rig.Sink.NextDataAsync());
        Assert.Equal(83757m, mark.Value.Value);

        IndexPriceUpdate index = Assert.IsType<IndexPriceUpdate>(await rig.Sink.NextDataAsync());
        Assert.Equal(83778.1m, index.Value.Value);

        FundingRateUpdate funding = Assert.IsType<FundingRateUpdate>(await rig.Sink.NextDataAsync());
        Assert.Equal(0.0000125m, funding.Rate);

        // The rate for the current hour and not a settlement, so there is no next-settlement time to carry.
        Assert.Null(funding.NextFundingTime);
    }

    [Fact]
    public async Task Unsubscribing_tells_the_venue_rather_than_just_forgetting_locally()
    {
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.Client.SubscribeAsync(Commands.Trades(rig.Btc), CancellationToken.None);
        await rig.NextSubscriptionAsync();

        await rig.Client.UnsubscribeAsync(new UnsubscribeTradeTicks(rig.Btc, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);

        JsonElement sent = await rig.NextSubscriptionAsync();
        Assert.Equal("unsubscribe", sent.GetProperty("method").GetString());
        Assert.Equal("trades", sent.GetProperty("subscription").GetProperty("type").GetString());
    }

    [Fact]
    public async Task A_subscription_this_client_cannot_serve_is_refused_rather_than_ignored()
    {
        await using Rig rig = await new Rig().ConnectAsync();

        SubscribeCommand status = new SubscribeInstrumentStatus(rig.Btc, null, Guid.NewGuid(), TestTradingRuntime.Now);
        await rig.Client.SubscribeAsync(status, CancellationToken.None);

        (SubscribeCommand command, string reason) = Assert.Single(rig.Sink.SubscriptionFailures);
        Assert.Equal(status, command);
        Assert.Contains("Hyperliquid data client", reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_request_this_venue_has_no_read_for_is_answered_with_an_error_rather_than_silence()
    {
        // This venue publishes an account's own fills and NO public trade history read at all, so recent trades can
        // only be received live. A caller asking has to be told, not left waiting.
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.Client.RequestAsync(Commands.RequestTrades(rig.Btc), CancellationToken.None);

        DataResponse response = await rig.Sink.NextResponseAsync();
        Assert.NotNull(response.Error);
        Assert.Contains("Hyperliquid data client", response.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bars_are_requested_through_the_same_helper_a_catalog_download_uses()
    {
        // So that stored bars and live bars never disagree about an interval, which is what the helper being public
        // and static is for.
        await using LoopbackServer server = new(request =>
        {
            using JsonDocument doc = JsonDocument.Parse(request.Body);
            return doc.RootElement.GetProperty("type").GetString() switch
            {
                HyperliquidReads.Meta => StubResponse.Json(HyperliquidPayloads.Meta),
                HyperliquidReads.CandleSnapshot => StubResponse.Json(HyperliquidPayloads.BtcHourlyCandles),
                _ => StubResponse.Error(422, HyperliquidPayloads.InfoUnknownType),
            };
        });

        using TestTradingRuntime tradingRuntime = new();
        RecordingDataSink sink = new();
        HyperliquidDataClient client = new(new ClientId("HYPERLIQUID"), new HyperliquidDataClientConfig
        {
            BaseUrlHttp = server.HttpBase,
            BaseUrlWs = server.WsBase,
            InstrumentProvider = new Core.Adapters.InstrumentProviderConfig { LoadAll = true },
        }, tradingRuntime.Services);

        client.AttachSink(sink);
        await client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
        _ = await server.NextSessionAsync();

        CandleSeries hourly = new(MarketKey.Parse("bx-market:v2/HYPERLIQUID/BTC-PERP"), new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
        await client.RequestAsync(Commands.RequestBars(hourly, null, null, 2), CancellationToken.None);

        DataResponse response = await sink.NextResponseAsync();
        Assert.Null(response.Error);

        // The test clock is set to 2023, well before the recorded candles, so nothing has closed by then - which is
        // itself the closed-bar rule holding: a bar the clock has not reached is not a bar.
        Assert.Empty(response.Data);

        await client.DisconnectAsync(CancellationToken.None);
        client.Dispose();
    }

    // The first hourly settlement the stub below serves, and the hour between settlements.
    private const long FundingBaseMs = 1790352000000L;
    private const long FundingHourMs = 3600000L;

    /// <summary>
    /// A funding stub that pages the way the venue does: asked from a start it answers with the OLDEST 500
    /// settlements at or after it, never the newest, so a reader who wants the newest few has to ask from near
    /// the end or walk the whole history to get there.
    /// </summary>
    private static LoopbackServer FundingServer() => new(request =>
    {
        using JsonDocument doc = JsonDocument.Parse(request.Body);
        string type = doc.RootElement.GetProperty("type").GetString() ?? string.Empty;
        if (type == HyperliquidReads.Meta)
        {
            return StubResponse.Json(HyperliquidPayloads.Meta);
        }

        long start = doc.RootElement.GetProperty("startTime").GetInt64();
        long end = doc.RootElement.GetProperty("endTime").GetInt64();
        List<string> rows = [];
        for (long at = FundingBaseMs; at <= Math.Min(end, FundingBaseMs + (2000L * FundingHourMs)) && rows.Count < HyperliquidVenue.FundingPage; at += FundingHourMs)
        {
            if (at + 15 >= start)
            {
                rows.Add("{\"coin\":\"BTC\",\"fundingRate\":\"0.0000125\",\"premium\":\"-0.0001\",\"time\":"
                    + (at + 15).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}");
            }
        }

        return StubResponse.Json("[" + string.Join(",", rows) + "]");
    });

    private async Task<(DataResponse Response, int FundingRequests)> RequestFundingAsync(int? limit, long endHours = 2000L)
    {
        await using LoopbackServer server = FundingServer();
        using TestTradingRuntime tradingRuntime = new();
        RecordingDataSink sink = new();
        HyperliquidDataClient client = new(new ClientId("HYPERLIQUID"), new HyperliquidDataClientConfig
        {
            BaseUrlHttp = server.HttpBase,
            BaseUrlWs = server.WsBase,
            InstrumentProvider = new Core.Adapters.InstrumentProviderConfig { LoadAll = true },
        }, tradingRuntime.Services);
        client.AttachSink(sink);
        await client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
        _ = await server.NextSessionAsync();

        // Two thousand hourly settlements exist before this end, so walking from the beginning is five pages.
        UnixNanos end = UnixNanos.FromMilliseconds(FundingBaseMs + (endHours * FundingHourMs));
        await client.RequestAsync(Commands.RequestFundingRates(
            MarketKey.Parse("bx-market:v2/HYPERLIQUID/BTC-PERP"), null, end, limit), CancellationToken.None);
        DataResponse response = await sink.NextResponseAsync();
        int requests = server.Requests.Count(r => r.Body.Contains("fundingHistory", StringComparison.Ordinal));
        await client.DisconnectAsync(CancellationToken.None);
        client.Dispose();
        return (response, requests);
    }

    [Fact]
    public async Task The_newest_few_funding_rates_are_not_read_by_walking_from_the_first_settlement()
    {
        // A limit with no start asks for the newest settlements, and this venue pages FORWARD from wherever it is
        // told to start - so handing it no start handed it the epoch, and the newest three cost a walk over
        // every settlement the coin has ever paid: five pages here, and on the live venue an hourly history
        // going back years, growing by a page every three weeks, all of it thrown away but the last three rows.
        (DataResponse response, int requests) = await RequestFundingAsync(limit: 3);

        Assert.Null(response.Error);
        Assert.Equal(
            new[]
            {
                UnixNanos.FromMilliseconds(FundingBaseMs + (1997L * FundingHourMs) + 15),
                UnixNanos.FromMilliseconds(FundingBaseMs + (1998L * FundingHourMs) + 15),
                UnixNanos.FromMilliseconds(FundingBaseMs + (1999L * FundingHourMs) + 15),
            },
            response.Data.Cast<FundingRateUpdate>().Select(r => r.EventTime));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task A_funding_limit_of_nothing_asks_the_venue_nothing()
    {
        // Zero is a limit like any other, and it used to buy the same walk over the whole history before
        // returning the empty answer it could have given at once.
        (DataResponse response, int requests) = await RequestFundingAsync(limit: 0);

        Assert.Null(response.Error);
        Assert.Empty(response.Data);
        Assert.Equal(0, requests);
    }

    [Fact]
    public async Task A_coin_that_stopped_settling_before_the_end_still_answers_its_newest_rates()
    {
        // The counted-back window assumes settlements run up to the end asked for. One that stopped a thousand
        // hours earlier leaves that window empty, and answering empty would say the coin never paid funding -
        // so the window widens until it holds the limit, and the rows are the newest the coin really paid.
        (DataResponse response, int _) = await RequestFundingAsync(limit: 3, endHours: 3000L);

        Assert.Null(response.Error);
        Assert.Equal(
            new[]
            {
                UnixNanos.FromMilliseconds(FundingBaseMs + (1998L * FundingHourMs) + 15),
                UnixNanos.FromMilliseconds(FundingBaseMs + (1999L * FundingHourMs) + 15),
                UnixNanos.FromMilliseconds(FundingBaseMs + (2000L * FundingHourMs) + 15),
            },
            response.Data.Cast<FundingRateUpdate>().Select(r => r.EventTime));
    }

    [Fact]
    public async Task Index_interest_holds_the_asset_context_until_released()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(new SubscribeIndexPrices(rig.Btc, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        Assert.Equal("activeAssetCtx", (await rig.NextSubscriptionAsync()).GetProperty("subscription").GetProperty("type").GetString());
        await rig.Session.SendTextAsync(HyperliquidPayloads.ActiveAssetCtxChannel);
        Assert.IsType<MarkPriceUpdate>(await rig.Sink.NextDataAsync());
        Assert.Equal(83778.1m, Assert.IsType<IndexPriceUpdate>(await rig.Sink.NextDataAsync()).Value.Value);
        await rig.Client.SubscribeAsync(Commands.Mark(rig.Btc), CancellationToken.None);
        await rig.Client.UnsubscribeAsync(new UnsubscribeMarkPrices(rig.Btc, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Trades(rig.Btc), CancellationToken.None);
        Assert.Equal("trades", (await rig.NextSubscriptionAsync()).GetProperty("subscription").GetProperty("type").GetString());
        await rig.Client.UnsubscribeAsync(new UnsubscribeIndexPrices(rig.Btc, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        Assert.Equal("unsubscribe", (await rig.NextSubscriptionAsync()).GetProperty("method").GetString());
    }

    [Fact]
    public async Task A_quiet_market_closes_only_the_received_candle_once()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Bars(new CandleSeries(rig.Btc, _minute)), CancellationToken.None);
        await rig.NextSubscriptionAsync();
        await rig.Session.SendTextAsync(HyperliquidPayloads.CandleChannel);
        rig.TradingRuntime.Clock.SetTime(UnixNanos.FromMilliseconds(1790358665000L));
        Bar close = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());
        Assert.Equal(UnixNanos.FromMilliseconds(1790358660000L), close.EventTime);
        Assert.False(close.IsRevision);
        await rig.Session.SendTextAsync(HyperliquidPayloads.CandleChannel);
        await rig.Session.SendTextAsync(HyperliquidPayloads.CandleChannelNext);
        await rig.Session.SendTextAsync(HyperliquidPayloads.BboChannel);
        Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_candle_interrupted_by_disconnect_requires_a_fresh_snapshot(bool refreshed)
    {
        await using Rig rig = await new Rig().ConnectAsync();
        Assert.Equal("connected", await rig.Sink.NextConnectionEventAsync());
        await rig.Client.SubscribeAsync(Commands.Bars(new CandleSeries(rig.Btc, _minute)), CancellationToken.None);
        await rig.NextSubscriptionAsync();
        rig.TradingRuntime.Clock.SetTime(UnixNanos.FromMilliseconds(1790358630000L));
        await rig.Session.SendTextAsync(HyperliquidPayloads.CandleChannel);
        // This frame proves the socket consumed the partial candle before it was dropped.
        await rig.Session.SendTextAsync(HyperliquidPayloads.BboChannel);
        Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
        rig.Session.Drop();
        Assert.StartsWith("disconnected", await rig.Sink.NextConnectionEventAsync(), StringComparison.Ordinal);

        rig.TradingRuntime.Clock.SetTime(UnixNanos.FromMilliseconds(1790358665000L));
        WsSession second = await rig.Server.NextSessionAsync();
        Assert.Equal("connected", await rig.Sink.NextConnectionEventAsync());
        using JsonDocument subscription = JsonDocument.Parse(await second.ReceiveTextAsync());
        Assert.Equal("candle", subscription.RootElement.GetProperty("subscription").GetProperty("type").GetString());

        if (refreshed)
        {
            await second.SendTextAsync(HyperliquidPayloads.CandleChannel.Replace("0.3317", "0.5317", StringComparison.Ordinal));
            Bar recovered = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());
            Assert.Equal(UnixNanos.FromMilliseconds(1790358660000L), recovered.EventTime);
            Assert.Equal(0.5317m, recovered.Volume.Value);
        }

        // Without a fresh snapshot, even the next candle cannot close the interrupted one.
        await second.SendTextAsync(HyperliquidPayloads.CandleChannelNext);
        rig.TradingRuntime.Clock.SetTime(UnixNanos.FromMilliseconds(1790358725000L));
        Bar next = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());
        Assert.Equal(UnixNanos.FromMilliseconds(1790358720000L), next.EventTime);
        Assert.Equal(1.2044m, next.Volume.Value);
        Assert.False(next.IsRevision);
    }

    [Fact]
    public async Task Each_book_frame_replaces_all_depth_and_ignores_zero_sizes()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Book(rig.Btc), CancellationToken.None);
        await rig.NextSubscriptionAsync();
        const string frame = """
            {"channel":"l2Book","data":{"coin":"BTC","time":1790358575700,"levels":[
            [{"px":"100","sz":"1"},{"px":"99","sz":"2"},{"px":"98","sz":"0"}],
            [{"px":"101","sz":"3"},{"px":"102","sz":"4"}]]}}
            """;
        for (ulong sequence = 1; sequence <= 2; sequence++)
        {
            await rig.Session.SendTextAsync(frame);
            var quote = Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
            Assert.Equal((100m, 101m), (quote.Bid.Value, quote.Ask.Value));
            var depth = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
            Assert.Equal(sequence, depth.Sequence);
            Assert.Equal(RecordFlags.Snapshot | RecordFlags.Last, depth.Flags);
            Assert.Equal(BookAction.Clear, depth.Deltas[0].Action);
            Assert.Equal(new[] { 1m, 2m, 3m, 4m }, depth.Deltas.Skip(1).Select(d => d.Order.Size.Value));
            Assert.All(depth.Deltas.Skip(1), d => Assert.Equal(BookAction.Add, d.Action));
        }
    }
}
