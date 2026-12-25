using System.Text.Json;
using Bytex.Adapters.Binance;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Binance;

// Why: these are the messages a live strategy trades on. Each documented stream payload must become the right
// engine type with the right side, price, size and venue timestamp, and subscriptions must survive a reconnect.
// The venue is a stub on 127.0.0.1 that speaks the combined-stream protocol; payloads follow the Binance docs.
public sealed class BinanceDataClientStreamTests
{
    private static readonly MarketKey _spotBtc = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT");
    private static readonly MarketKey _perpBtc = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP");

    /// <summary>The coin-margined perpetual, in the venue's own spelling: no dash is added where it wrote one.</summary>
    private static readonly MarketKey _coinMBtc = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSD_PERP");

    private sealed class Rig : IAsyncDisposable
    {
        private Rig(LoopbackServer server, TestTradingRuntime tradingRuntime, BinanceDataClient client, RecordingDataSink sink, WsSession session, WsSession? market)
        {
            Server = server;
            TradingRuntime = tradingRuntime;
            Client = client;
            Sink = sink;
            Session = session;
            Market = market;
        }

        public LoopbackServer Server { get; }

        public TestTradingRuntime TradingRuntime { get; }

        public BinanceDataClient Client { get; }

        public RecordingDataSink Sink { get; }

        /// <summary>
        /// Spot and coin-margined futures: the single combined stream. USD-margined futures: the /public route
        /// (book tickers, trades, depth).
        /// </summary>
        public WsSession Session { get; }

        /// <summary>USD-margined futures only: the /market route (klines, mark prices, aggregated trades).</summary>
        public WsSession? Market { get; }

        public static async Task<Rig> ConnectAsync(BinanceAccountType type, bool handleRevisedBars = false)
        {
            Routes routes = new Routes()
                .On("GET", "/api/v3/exchangeInfo", BinancePayloads.SpotExchangeInfo)
                .On("GET", "/fapi/v1/exchangeInfo", BinancePayloads.FuturesExchangeInfo)
                .On("GET", "/dapi/v1/exchangeInfo", BinancePayloads.CoinMExchangeInfo)
                .On("GET", "/api/v3/depth", BinancePayloads.DepthSnapshot)
                .On("GET", "/fapi/v1/depth", BinancePayloads.DepthSnapshot)
                .On("GET", "/dapi/v1/depth", BinancePayloads.CoinMDepthSnapshot);
            LoopbackServer server = new(routes.Handle);
            TestTradingRuntime tradingRuntime = new();
            BinanceDataClientConfig config = new()
            {
                AccountType = type,
                BaseUrlHttp = server.HttpBase,
                BaseUrlWs = server.WsBase,
                HandleRevisedBars = handleRevisedBars,
                InstrumentProvider = new Core.Adapters.InstrumentProviderConfig { LoadAll = true },
            };
            BinanceDataClient client = new(new ClientId("BINANCE"), config, tradingRuntime.Services);
            RecordingDataSink sink = new();
            client.AttachSink(sink);
            await client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
            WsSession session = await server.NextSessionAsync();
            WsSession? market = null;
            if (type == BinanceAccountType.UsdMFutures)
            {
                // The server hands sessions over as their handshakes finish, which is not always the order the client opened them in.
                WsSession other = await server.NextSessionAsync();
                (session, market) = session.Path.StartsWith("/market", StringComparison.Ordinal) ? (other, session) : (session, other);
            }

            return new Rig(server, tradingRuntime, client, sink, session, market);
        }

        /// <summary>Next control message from the client as "METHOD stream,stream" with the streams sorted.</summary>
        public async Task<string> NextControlMessageAsync(WsSession? session = null)
        {
            using JsonDocument doc = JsonDocument.Parse(await (session ?? Session).ReceiveTextAsync());
            return doc.RootElement.GetProperty("method").GetString() + " " + string.Join(",", doc.RootElement.GetProperty("params").EnumerateArray().Select(p => p.GetString()!).Order(StringComparer.Ordinal));
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            TradingRuntime.Dispose();
            await Server.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(BinanceAccountType.Spot, 2, "/stream", null, "/api/v3/exchangeInfo")]
    [InlineData(BinanceAccountType.UsdMFutures, 2, "/public/stream", "/market/stream", "/fapi/v1/exchangeInfo")]

    // One socket on the coin-margined family, and its own catalog path. Three of the fixture's five contracts are
    // tradable; the other two are the ones that state their tradability in contractStatus rather than in status.
    [InlineData(BinanceAccountType.CoinMFutures, 3, "/stream", null, "/dapi/v1/exchangeInfo")]
    public async Task Connecting_loads_instruments_publishes_them_and_opens_the_combined_stream_route(
        BinanceAccountType type,
        int expectedInstruments,
        string publicRoute,
        string? marketRoute,
        string catalogPath)
    {
        await using Rig rig = await Rig.ConnectAsync(type);

        Assert.Equal(publicRoute, rig.Session.Path);
        Assert.Equal(marketRoute, rig.Market?.Path);
        Assert.True(rig.Client.IsConnected);
        Assert.Equal("connected", await rig.Sink.NextConnectionEventAsync());
        Assert.Equal(expectedInstruments, rig.Sink.Instruments.Count);
        Assert.Equal(catalogPath, Assert.Single(rig.Server.Requests).Path);
    }

    [Fact]
    public async Task The_coin_margined_family_carries_every_stream_kind_on_the_one_socket_it_opens()
    {
        // Measured on 2026-09-25: its unrouted /stream was subscribed to all six stream kinds this client uses,
        // three times for twenty-five seconds each, and every one of them delivered on every run. So the client
        // opens one socket - splitting it would add a second thing that can drop and mark a healthy client down -
        // and every subscription has to land on that one rather than on a /market route that is not there.
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.CoinMFutures);

        await rig.Client.SubscribeAsync(Commands.Quotes(_coinMBtc), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Trades(_coinMBtc), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Bars(CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSD_PERP/minute/1/last/provider")), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Mark(_coinMBtc), CancellationToken.None);

        Assert.Null(rig.Market);
        Assert.Equal("SUBSCRIBE btcusd_perp@bookTicker", await rig.NextControlMessageAsync());
        Assert.Equal("SUBSCRIBE btcusd_perp@trade", await rig.NextControlMessageAsync());
        Assert.Equal("SUBSCRIBE btcusd_perp@kline_1m", await rig.NextControlMessageAsync());
        Assert.Equal("SUBSCRIBE btcusd_perp@markPrice@1s", await rig.NextControlMessageAsync());
    }

    [Fact]
    public async Task A_coin_margined_bookTicker_sizes_the_quote_in_contracts_and_keeps_the_venues_own_id()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.CoinMFutures);

        await rig.Session.SendTextAsync(BinancePayloads.CoinMBookTicker);

        QuoteTick quote = Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());

        // The venue's own spelling, because that is what the catalog produced - a frame naming BTCUSD_PERP has to
        // resolve to the instrument the provider holds, or the data is dropped as belonging to nothing.
        Assert.Equal(_coinMBtc, quote.MarketKey);
        Assert.Equal(new Price(83_732.4m, 1), quote.Bid);
        Assert.Equal(new Price(83_732.5m, 1), quote.Ask);

        // Whole contracts, at this family's own size precision of zero - not a fraction of a coin.
        Assert.Equal(new Quantity(680m, 0), quote.BidSize);
        Assert.Equal(new Quantity(2458m, 0), quote.AskSize);
        Assert.Equal(1_790_373_637_547_000_000L, quote.EventTime.Value);
    }

    [Fact]
    public async Task A_coin_margined_kline_is_close_stamped_and_its_volume_is_a_number_of_contracts()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.CoinMFutures);
        CandleSeries candleSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSD_PERP/minute/1/last/provider");
        await rig.Client.SubscribeAsync(Commands.Bars(candleSeries), CancellationToken.None);

        await rig.Session.SendTextAsync(BinancePayloads.CoinMKlineClosed);

        Bar bar = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());

        // The close in the frame plus one millisecond: the end of the minute that opened at "t".
        Assert.Equal(1_790_373_660_000_000_000L, bar.EventTime.Value);
        Assert.Equal(new Price(83_732.4m, 1), bar.Close);

        // "v" is contracts on this family and the coin they are worth is in "q"; the instrument is sized in
        // contracts, so the volume needs no conversion and 180 stays 180.
        Assert.Equal(new Quantity(180m, 0), bar.Volume);
        Assert.False(bar.IsRevision);
    }

    [Fact]
    public async Task A_coin_margined_mark_price_frame_carries_the_mark_the_index_and_the_funding_rate()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.CoinMFutures);

        await rig.Session.SendTextAsync(BinancePayloads.CoinMMarkPrice);

        MarkPriceUpdate mark = Assert.IsType<MarkPriceUpdate>(await rig.Sink.NextDataAsync());
        IndexPriceUpdate index = Assert.IsType<IndexPriceUpdate>(await rig.Sink.NextDataAsync());
        FundingRateUpdate funding = Assert.IsType<FundingRateUpdate>(await rig.Sink.NextDataAsync());

        Assert.Equal(_coinMBtc, mark.MarketKey);
        Assert.Equal(new Price(83_732.5m, 1), mark.Value);
        Assert.Equal(new Price(83_786.2m, 1), index.Value);
        Assert.Equal(-0.00000573m, funding.Rate);
        Assert.Equal(UnixNanos.FromMilliseconds(1_790_380_800_000L), funding.NextFundingTime);
    }

    [Fact]
    public async Task A_coin_margined_book_snapshot_and_delta_are_sized_in_contracts()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.CoinMFutures);

        await rig.Client.SubscribeAsync(Commands.Book(_coinMBtc), CancellationToken.None);

        OrderBookDeltas snapshot = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        Assert.Equal(_coinMBtc, snapshot.MarketKey);
        Assert.Equal(new Quantity(5078m, 0), snapshot.Deltas[1].Order.Size);

        await rig.Session.SendTextAsync(BinancePayloads.CoinMDepthUpdate);

        OrderBookDeltas update = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        Assert.Equal(new Quantity(1382m, 0), update.Deltas[0].Order.Size);

        // A zero size is the venue saying the level is gone, on this family as on the others.
        Assert.Equal(BookAction.Delete, update.Deltas[1].Action);

        // And the snapshot came from this family's own depth path.
        Assert.Contains(rig.Server.Requests, r => r.Path == "/dapi/v1/depth");
    }

    [Fact]
    public async Task A_quote_subscription_requests_the_lower_case_bookTicker_stream_once()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.UsdMFutures);

        await rig.Client.SubscribeAsync(Commands.Quotes(_perpBtc), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Quotes(_perpBtc), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Trades(_perpBtc), CancellationToken.None);

        Assert.Equal("SUBSCRIBE btcusdt@bookTicker", await rig.NextControlMessageAsync());
        Assert.Equal("SUBSCRIBE btcusdt@trade", await rig.NextControlMessageAsync()); // no duplicate bookTicker request in between
    }

    [Fact]
    public async Task A_spot_bookTicker_becomes_a_quote_stamped_with_the_clock_because_the_payload_has_no_event_time()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.Spot);
        await rig.Client.SubscribeAsync(Commands.Quotes(_spotBtc), CancellationToken.None);

        await rig.Session.SendTextAsync(BinancePayloads.SubscriptionAck);
        await rig.Session.SendTextAsync(BinancePayloads.SpotBookTicker);

        QuoteTick quote = Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
        Assert.Equal(_spotBtc, quote.MarketKey);
        Assert.Equal(new Price(25_000.35m, 2), quote.Bid);
        Assert.Equal(new Price(25_000.36m, 2), quote.Ask);
        Assert.Equal(new Quantity(31.21m, 5), quote.BidSize);
        Assert.Equal(new Quantity(40.66m, 5), quote.AskSize);
        Assert.Equal(TestTradingRuntime.Now, quote.EventTime);
        Assert.Equal(TestTradingRuntime.Now, quote.CreatedTime);
    }

    [Fact]
    public async Task A_futures_bookTicker_maps_to_the_perpetual_id_and_carries_the_venue_event_time_in_nanoseconds()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.UsdMFutures);

        await rig.Session.SendTextAsync(BinancePayloads.FuturesBookTicker);

        QuoteTick quote = Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
        Assert.Equal(_perpBtc, quote.MarketKey);
        Assert.Equal(new Price(25_000.3m, 1), quote.Bid);
        Assert.Equal(new Price(25_000.4m, 1), quote.Ask);
        Assert.Equal(new Quantity(31.21m, 3), quote.BidSize);
        Assert.Equal(1_568_014_460_893_000_000L, quote.EventTime.Value);
        Assert.Equal(TestTradingRuntime.Now, quote.CreatedTime);
    }

    [Fact]
    public async Task The_trade_aggressor_is_the_seller_when_the_buyer_was_the_maker_and_the_buyer_otherwise()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.Spot);

        await rig.Session.SendTextAsync(BinancePayloads.SpotTradeBuyerIsMaker);
        await rig.Session.SendTextAsync(BinancePayloads.SpotTradeBuyerIsTaker);

        TradeTick first = Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync());
        TradeTick second = Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync());
        Assert.Equal(AggressorSide.Seller, first.Aggressor);
        Assert.Equal(new Price(25_000.10m, 2), first.Price);
        Assert.Equal(new Quantity(0.1m, 5), first.Size);
        Assert.Equal(new TradeId("12345"), first.TradeId);
        Assert.Equal(1_672_515_782_134_000_000L, first.EventTime.Value); // trade time "T", not event time "E"
        Assert.Equal(AggressorSide.Buyer, second.Aggressor);
        Assert.Equal(new TradeId("12346"), second.TradeId);
    }

    [Fact]
    public async Task Only_the_closed_kline_becomes_a_bar_and_it_is_stamped_with_the_close_of_its_interval()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.Spot);
        CandleSeries candleSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider");
        await rig.Client.SubscribeAsync(Commands.Bars(candleSeries), CancellationToken.None);
        Assert.Equal("SUBSCRIBE btcusdt@kline_1m", await rig.NextControlMessageAsync());

        await rig.Session.SendTextAsync(BinancePayloads.KlineOpen);
        await rig.Session.SendTextAsync(BinancePayloads.KlineClosed);

        Bar bar = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());
        Assert.Equal(candleSeries, bar.CandleSeries);
        Assert.Equal(new Price(25_000.00m, 2), bar.Open);
        Assert.Equal(new Price(25_030.00m, 2), bar.High);
        Assert.Equal(new Price(24_990.00m, 2), bar.Low);
        Assert.Equal(new Price(25_015.50m, 2), bar.Close);
        Assert.Equal(new Quantity(18.75m, 5), bar.Volume);
        Assert.Equal(1_672_515_840_000_000_000L, bar.EventTime.Value); // 1672515839999 ms close time + 1 ms
        Assert.False(bar.IsRevision);
    }

    [Fact]
    public async Task With_handleRevisedBars_the_forming_kline_is_forwarded_and_flagged_as_a_revision()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.Spot, handleRevisedBars: true);
        await rig.Client.SubscribeAsync(Commands.Bars(CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider")), CancellationToken.None);
        await rig.NextControlMessageAsync();

        await rig.Session.SendTextAsync(BinancePayloads.KlineOpen);
        await rig.Session.SendTextAsync(BinancePayloads.KlineClosed);

        Bar forming = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());
        Bar closed = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());
        Assert.True(forming.IsRevision);
        Assert.Equal(new Price(25_010.00m, 2), forming.Close);
        Assert.False(closed.IsRevision);
    }

    [Fact]
    public async Task A_book_subscription_publishes_a_rest_snapshot_first_and_then_stream_deltas()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.Spot);

        await rig.Client.SubscribeAsync(Commands.Book(_spotBtc, depth: 5000), CancellationToken.None);
        await rig.Session.SendTextAsync(BinancePayloads.DepthUpdate);
        await rig.Session.SendTextAsync(BinancePayloads.DepthUpdate
            .Replace("157,\"u\":160", "1027025,\"u\":1027028", StringComparison.Ordinal));

        Assert.Equal("SUBSCRIBE btcusdt@depth@100ms", await rig.NextControlMessageAsync());
        RecordedRequest depthRequest = Assert.Single(rig.Server.RequestsTo("/api/v3/depth"));
        Assert.Equal("BTCUSDT", depthRequest.Query("symbol"));
        Assert.Equal("1000", depthRequest.Query("limit")); // the venue maximum, not the 5000 that was asked for

        OrderBookDeltas snapshot = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        Assert.True(snapshot.IsSnapshot);
        Assert.Equal(1_027_024UL, snapshot.Sequence);
        Assert.Equal([BookAction.Clear, BookAction.Add, BookAction.Add, BookAction.Add], snapshot.Deltas.Select(d => d.Action));
        Assert.Equal([OrderSide.Buy, OrderSide.Buy, OrderSide.Sell], snapshot.Deltas.Skip(1).Select(d => d.Order.Side));
        Assert.Equal(new Price(25_000.02m, 2), snapshot.Deltas[3].Order.Price);
        Assert.Equal(new Quantity(12m, 5), snapshot.Deltas[3].Order.Size);

        OrderBookDeltas update = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        Assert.False(update.IsSnapshot);
        Assert.Equal(1_027_028UL, update.Sequence); // final update id "u"
        Assert.Equal(1_672_515_782_136_000_000L, update.EventTime.Value);
        Assert.Equal([BookAction.Update, BookAction.Delete, BookAction.Update], update.Deltas.Select(d => d.Action)); // zero size removes the level
        Assert.Equal([OrderSide.Buy, OrderSide.Buy, OrderSide.Sell], update.Deltas.Select(d => d.Order.Side));
        Assert.Equal(new Price(24_999.99m, 2), update.Deltas[1].Order.Price);
    }

    [Fact]
    public async Task One_markPrice_message_yields_mark_price_index_price_and_funding_rate_updates()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.UsdMFutures);
        await rig.Client.SubscribeAsync(Commands.Mark(_perpBtc), CancellationToken.None);
        Assert.Equal("SUBSCRIBE btcusdt@markPrice@1s", await rig.NextControlMessageAsync(rig.Market));

        await rig.Market!.SendTextAsync(BinancePayloads.MarkPriceUpdate);

        MarkPriceUpdate mark = Assert.IsType<MarkPriceUpdate>(await rig.Sink.NextDataAsync());
        IndexPriceUpdate index = Assert.IsType<IndexPriceUpdate>(await rig.Sink.NextDataAsync());
        FundingRateUpdate funding = Assert.IsType<FundingRateUpdate>(await rig.Sink.NextDataAsync());
        Assert.Equal(_perpBtc, mark.MarketKey);
        Assert.Equal(11_794.2m, mark.Value.Value); // 11794.15 on a 0.1 tick grid
        Assert.Equal(11_784.6m, index.Value.Value);
        Assert.Equal(0.00038167m, funding.Rate);
        Assert.Equal(1_562_306_400_000_000_000L, funding.NextFundingTime!.Value.Value);
        Assert.Equal(1_562_305_380_000_000_000L, mark.EventTime.Value);
    }

    [Fact]
    public async Task On_futures_klines_go_to_the_market_route_and_quotes_to_the_public_route()
    {
        // The venue acknowledges a kline subscription on the public route and then never delivers it, so the route is part of the contract.
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.UsdMFutures);
        CandleSeries candleSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT-PERP/minute/1/last/provider");

        await rig.Client.SubscribeAsync(Commands.Bars(candleSeries), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Quotes(_perpBtc), CancellationToken.None);

        Assert.Equal("SUBSCRIBE btcusdt@kline_1m", await rig.NextControlMessageAsync(rig.Market));
        Assert.Equal("SUBSCRIBE btcusdt@bookTicker", await rig.NextControlMessageAsync(rig.Session));

        await rig.Market!.SendTextAsync(BinancePayloads.KlineClosed);
        Bar bar = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());
        Assert.Equal(candleSeries, bar.CandleSeries);
        Assert.Equal(new Price(25_015.5m, 1), bar.Close);

        await rig.Client.UnsubscribeAsync(new UnsubscribeBars(candleSeries, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        Assert.Equal("UNSUBSCRIBE btcusdt@kline_1m", await rig.NextControlMessageAsync(rig.Market));
    }

    [Fact]
    public async Task On_futures_a_dropped_route_resubscribes_only_its_own_streams()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.UsdMFutures);
        await rig.Client.SubscribeAsync(Commands.Bars(CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT-PERP/minute/1/last/provider")), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Mark(_perpBtc), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Quotes(_perpBtc), CancellationToken.None);
        await rig.NextControlMessageAsync(rig.Market);
        await rig.NextControlMessageAsync(rig.Market);
        await rig.NextControlMessageAsync(rig.Session);

        rig.Market!.Drop();
        WsSession second = await rig.Server.NextSessionAsync();

        Assert.Equal("/market/stream", second.Path);
        Assert.Equal("SUBSCRIBE btcusdt@kline_1m,btcusdt@markPrice@1s", await rig.NextControlMessageAsync(second));
    }

    [Fact]
    public async Task Mark_price_subscriptions_are_refused_on_spot_with_a_reason_instead_of_being_ignored()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.Spot);
        SubscribeMarkPrices command = Commands.Mark(_spotBtc);

        await rig.Client.SubscribeAsync(command, CancellationToken.None);

        (SubscribeCommand failed, string reason) = Assert.Single(rig.Sink.SubscriptionFailures);
        Assert.Same(command, failed);
        Assert.Contains("SubscribeMarkPrices", reason);
    }

    [Fact]
    public async Task Unsubscribing_sends_UNSUBSCRIBE_for_that_stream_only_when_it_was_subscribed()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.Spot);
        await rig.Client.SubscribeAsync(Commands.Trades(_spotBtc), CancellationToken.None);

        await rig.Client.UnsubscribeAsync(new UnsubscribeQuoteTicks(_spotBtc, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        await rig.Client.UnsubscribeAsync(new UnsubscribeTradeTicks(_spotBtc, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);

        Assert.Equal("SUBSCRIBE btcusdt@trade", await rig.NextControlMessageAsync());
        Assert.Equal("UNSUBSCRIBE btcusdt@trade", await rig.NextControlMessageAsync());
    }

    [Fact]
    public async Task After_a_dropped_connection_every_active_stream_is_resubscribed_and_the_gap_is_reported()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.Spot);
        await rig.Client.SubscribeAsync(Commands.Quotes(_spotBtc), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Trades(_spotBtc), CancellationToken.None);
        await rig.NextControlMessageAsync();
        await rig.NextControlMessageAsync();
        Assert.Equal("connected", await rig.Sink.NextConnectionEventAsync());

        rig.Session.Drop();
        WsSession second = await rig.Server.NextSessionAsync();
        string resubscription = await rig.NextControlMessageAsync(second);

        Assert.StartsWith("disconnected", await rig.Sink.NextConnectionEventAsync());
        Assert.Equal("SUBSCRIBE btcusdt@bookTicker,btcusdt@trade", resubscription);
    }

    [Fact]
    public async Task Malformed_and_unknown_symbol_messages_are_skipped_without_breaking_the_stream()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.Spot);

        await rig.Session.SendTextAsync("{not json");
        await rig.Session.SendTextAsync(BinancePayloads.SpotBookTicker.Replace("BTCUSDT", "DOGEUSDT", StringComparison.Ordinal));
        await rig.Session.SendTextAsync(BinancePayloads.SpotTradeBuyerIsTaker);

        TradeTick first = Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync());
        Assert.Equal(new TradeId("12346"), first.TradeId);
    }

    [Fact]
    public async Task Stream_data_for_a_dated_futures_contract_is_published_under_its_dated_market_key()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.UsdMFutures);
        string datedTicker = BinancePayloads.FuturesBookTicker.Replace("BTCUSDT", "BTCUSDT_250926", StringComparison.Ordinal).Replace("btcusdt", "btcusdt_250926", StringComparison.Ordinal);

        await rig.Session.SendTextAsync(datedTicker);
        await rig.Session.SendTextAsync(BinancePayloads.FuturesBookTicker);

        QuoteTick first = Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
        Assert.Equal(MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT_250926"), first.MarketKey);
    }

    [Fact]
    public async Task The_mark_stream_outlives_individual_subscribers()
    {
        await using Rig rig = await Rig.ConnectAsync(BinanceAccountType.UsdMFutures);
        await rig.Client.SubscribeAsync(Commands.Mark(_perpBtc), CancellationToken.None);
        await rig.Client.SubscribeAsync(new SubscribeIndexPrices(_perpBtc, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        await rig.Client.SubscribeAsync(new SubscribeFundingRates(_perpBtc, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        Assert.Equal("SUBSCRIBE btcusdt@markPrice@1s", await rig.NextControlMessageAsync(rig.Market));
        await rig.Client.UnsubscribeAsync(new UnsubscribeMarkPrices(_perpBtc, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        await rig.Client.UnsubscribeAsync(new UnsubscribeIndexPrices(_perpBtc, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Bars(CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT-PERP/minute/1/last/provider")), CancellationToken.None);
        Assert.Equal("SUBSCRIBE btcusdt@kline_1m", await rig.NextControlMessageAsync(rig.Market));
        await rig.Client.UnsubscribeAsync(new UnsubscribeFundingRates(_perpBtc, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        Assert.Equal("UNSUBSCRIBE btcusdt@markPrice@1s", await rig.NextControlMessageAsync(rig.Market));
    }

    [Theory]
    [InlineData(BinanceAccountType.UsdMFutures, 25, "/fapi/v1/depth", "50")]
    [InlineData(BinanceAccountType.UsdMFutures, 200, "/fapi/v1/depth", "500")]
    [InlineData(BinanceAccountType.CoinMFutures, 25, "/dapi/v1/depth", "50")]
    [InlineData(BinanceAccountType.Spot, 25, "/api/v3/depth", "25")]
    public async Task Snapshot_sizes_follow_the_selected_family(BinanceAccountType type, int requested, string path, string expected)
    {
        await using Rig rig = await Rig.ConnectAsync(type);
        MarketKey id = type == BinanceAccountType.Spot ? _spotBtc : type == BinanceAccountType.UsdMFutures ? _perpBtc : _coinMBtc;
        await rig.Client.SubscribeAsync(Commands.Book(id, requested), CancellationToken.None);
        Assert.Equal(expected, Assert.Single(rig.Server.RequestsTo(path)).Query("limit"));
    }

    [Theory]
    [InlineData(BinanceAccountType.UsdMFutures)]
    [InlineData(BinanceAccountType.CoinMFutures)]
    public async Task Futures_refuse_one_second_candles(BinanceAccountType type)
    {
        await using Rig rig = await Rig.ConnectAsync(type);
        var id = type == BinanceAccountType.UsdMFutures ? _perpBtc : _coinMBtc;
        var command = Commands.Bars(new CandleSeries(id, new SamplingRule(1, SamplingMethod.Second, PriceType.Last)));
        await rig.Client.SubscribeAsync(command, CancellationToken.None);
        Assert.Same(command, Assert.Single(rig.Sink.SubscriptionFailures).Command);
    }

    [Theory]
    [InlineData(BinanceAccountType.Spot, "/api/v3/exchangeInfo", "/api/v3/depth", "bx-market:v2/BINANCE/BTCUSDT", false)]
    [InlineData(BinanceAccountType.UsdMFutures, "/fapi/v1/exchangeInfo", "/fapi/v1/depth", "bx-market:v2/BINANCE/BTCUSDT-PERP", true)]
    public async Task A_live_depth_sequence_gap_triggers_a_fresh_snapshot_resync(
        BinanceAccountType type,
        string infoPath,
        string depthPath,
        string marketKeyText,
        bool futures)
    {
        int snapshotCalls = 0;
        Routes routes = new Routes()
            .On("GET", infoPath, futures ? BinancePayloads.FuturesExchangeInfo : BinancePayloads.SpotExchangeInfo)
            .On("GET", depthPath, _ =>
            {
                int call = Interlocked.Increment(ref snapshotCalls);
                return StubResponse.Json(call == 1
                    ? BinancePayloads.DepthSnapshot
                    : """{"lastUpdateId":1027038,"bids":[["25005.00","3.00000000"]],"asks":[["25006.00","4.00000000"]]}""");
            });

        await using LoopbackServer server = new(routes.Handle);
        using TestTradingRuntime tradingRuntime = new();
        BinanceDataClient client = new(new ClientId("BINANCE"), new BinanceDataClientConfig
        {
            AccountType = type,
            BaseUrlHttp = server.HttpBase,
            BaseUrlWs = server.WsBase,
            InstrumentProvider = new Core.Adapters.InstrumentProviderConfig { LoadAll = true },
        }, tradingRuntime.Services);
        RecordingDataSink sink = new();
        client.AttachSink(sink);

        try
        {
            await client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
            WsSession session = await server.NextSessionAsync();
            if (futures)
            {
                WsSession other = await server.NextSessionAsync();
                if (session.Path.StartsWith("/market", StringComparison.Ordinal)) { session = other; }
            }

            MarketKey id = MarketKey.Parse(marketKeyText);
            await client.SubscribeAsync(Commands.Book(id), CancellationToken.None).WaitAsync(Wait.Timeout);

            OrderBookDeltas firstSnapshot = Assert.IsType<OrderBookDeltas>(await sink.NextDataAsync());
            Assert.True(firstSnapshot.IsSnapshot);
            Assert.Equal(1_027_024UL, firstSnapshot.Sequence);

            string firstDelta = futures
                ? """{"stream":"btcusdt@depth@100ms","data":{"e":"depthUpdate","E":1672515782136,"s":"BTCUSDT","U":1027025,"u":1027028,"pu":1027024,"b":[["25000.00","1.50000"]],"a":[["25000.01","2.00000"]]}}"""
                : """{"stream":"btcusdt@depth@100ms","data":{"e":"depthUpdate","E":1672515782136,"s":"BTCUSDT","U":1027025,"u":1027028,"b":[["25000.00","1.50000"]],"a":[["25000.01","2.00000"]]}}""";
            await session.SendTextAsync(firstDelta);

            OrderBookDeltas applied = Assert.IsType<OrderBookDeltas>(await sink.NextDataAsync());
            Assert.False(applied.IsSnapshot);
            Assert.Equal(1_027_028UL, applied.Sequence);

            // Sequence gap: Spot skips 1027029..1027034 (U != prev_u + 1); Futures reports pu=1027034 != 1027028.
            string gappedDelta = futures
                ? """{"stream":"btcusdt@depth@100ms","data":{"e":"depthUpdate","E":1672515782236,"s":"BTCUSDT","U":1027035,"u":1027040,"pu":1027034,"b":[["25005.00","2.50000"]],"a":[]}}"""
                : """{"stream":"btcusdt@depth@100ms","data":{"e":"depthUpdate","E":1672515782236,"s":"BTCUSDT","U":1027035,"u":1027040,"b":[["25005.00","2.50000"]],"a":[]}}""";
            await session.SendTextAsync(gappedDelta);

            OrderBookDeltas resyncSnapshot = Assert.IsType<OrderBookDeltas>(await sink.NextDataAsync());
            Assert.True(resyncSnapshot.IsSnapshot);
            Assert.Equal(1_027_038UL, resyncSnapshot.Sequence);

            OrderBookDeltas postResyncDelta = Assert.IsType<OrderBookDeltas>(await sink.NextDataAsync());
            Assert.False(postResyncDelta.IsSnapshot);
            Assert.Equal(1_027_040UL, postResyncDelta.Sequence);
            Assert.Equal(2, server.RequestsTo(depthPath).Count);
        }
        finally
        {
            client.Dispose();
        }
    }
}
