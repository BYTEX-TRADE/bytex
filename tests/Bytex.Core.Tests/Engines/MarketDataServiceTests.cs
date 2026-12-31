using Bytex.Core.Adapters;
using Bytex.Core.Caching;
using Bytex.Core.Engines;
using Bytex.Core.Messaging;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Timing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Core.Tests.Engines;

// Why: the data engine is the only path from a venue to a strategy. Subscriptions must be reference counted
// towards the client, and every element must be in the cache before it is published on its topic.
public class MarketDataServiceTests
{
    private sealed class Harness
    {
        public Harness(MarketDataServiceConfig? config = null, bool registerClient = true)
        {
            Clock = new TestClock(TestOrders.T0);
            Bus = new MessageBus(TestIds.ModuleHost);
            Cache = new Cache();
            Engine = new MarketDataService(Bus, Cache, config);
            Engine.Initialize(Clock, NullLoggerFactory.Instance);
            Services = new TradingRuntimeServices(Clock, Cache, Bus, NullLoggerFactory.Instance, TestIds.ModuleHost, TradingEnvironment.Backtest);
            Client = new RecordingDataClient(Services, TestIds.Binance);
            if (registerClient)
            {
                Engine.RegisterClient(Client);
            }

            Cache.AddInstrument(TestInstruments.BtcUsdt());
        }

        public TestClock Clock { get; }

        public MessageBus Bus { get; }

        public Cache Cache { get; }

        public MarketDataService Engine { get; }

        public TradingRuntimeServices Services { get; }

        public RecordingDataClient Client { get; }

        public BusRecorder Record(string pattern)
        {
            BusRecorder recorder = new();
            Bus.Subscribe(pattern, recorder.Handle);
            return recorder;
        }

        public void Execute(object command) => Bus.Send(Endpoints.MarketDataServiceExecute, command);
    }

    private static UnixNanos At(int minutes, int seconds) => TestOrders.T0 + new TimeSpan(0, minutes, seconds);

    private static QuoteTick Quote(string bid, string ask, UnixNanos? ts = null) =>
        new(TestIds.BtcUsdt, Price.Parse(bid), Price.Parse(ask), Quantity.Parse("1.000"), Quantity.Parse("1.000"), ts ?? TestOrders.T0, ts ?? TestOrders.T0);

    private static TradeTick Trade(string price, string size, UnixNanos ts, string id = "T") =>
        new(TestIds.BtcUsdt, Price.Parse(price), Quantity.Parse(size), AggressorSide.Buyer, new TradeId(id), ts, ts);

    private static SubscribeQuoteTicks SubscribeQuotes(ClientId? clientId = null) => new(TestIds.BtcUsdt, clientId, Guid.NewGuid(), TestOrders.T0);

    private static UnsubscribeQuoteTicks UnsubscribeQuotes() => new(TestIds.BtcUsdt, null, Guid.NewGuid(), TestOrders.T0);

    private static CandleSeries Minutes(int count, CandleOrigin origin = CandleOrigin.Provider) =>
        new(TestIds.BtcUsdt, new SamplingRule(count, SamplingMethod.Minute, PriceType.Last), origin);

    private static Bar Close(CandleSeries series, int minute, string volume = "1.000") =>
        new(series, Price.Parse("100"), Price.Parse("100"), Price.Parse("100"), Price.Parse("100"),
            Quantity.Parse(volume), At(minute, 0), At(minute, 0));

    [Fact]
    public void History_merges_by_time_without_shadowing_live_data_or_depleting_the_queue()
    {
        Harness h = new();
        var key = TestIds.BtcUsdt;
        var book = h.Cache.GetOrCreateOrderBook(key, BookType.L2);
        book.Apply(Quote("99", "101"));
        var order = TestOrders.Limit("ask", key, OrderSide.Sell, "1", "101");
        h.Cache.OwnOrders.Joined(order, 101m, book, TestOrders.T0);
        h.Engine.Process(Trade("100", "1", At(3, 0), "LIVE"));
        h.Engine.Process(Quote("99", "101", At(3, 0)));
        h.Engine.Process(Close(Minutes(1), 3));
        DataResponse response = new(Guid.NewGuid(), h.Client.ClientId, TestIds.Binance, typeof(IData),
            [Trade("101", "1", At(2, 0), "B"), Trade("101", "1", At(1, 0), "A"),
                Quote("50", "51", At(1, 0)), Close(Minutes(1), 1)], At(4, 0));
        h.Engine.OnResponse(response);
        h.Engine.OnResponse(response);
        Assert.Equal([At(3, 0), At(2, 0), At(1, 0)], h.Cache.TradeTicks(key).Select(t => t.EventTime));
        Assert.Equal([At(3, 0), At(1, 0)], h.Cache.QuoteTicks(key).Select(t => t.EventTime));
        Assert.Equal([At(3, 0), At(1, 0)], h.Cache.Bars(Minutes(1)).Select(t => t.EventTime));
        Assert.Equal(1m, h.Cache.OwnOrders.SizeAhead(order.ClientOrderId));
    }

    [Fact]
    public void Historical_funding_updates_an_empty_cache_but_never_overwrites_a_newer_rate()
    {
        Harness h = new();
        FundingRateUpdate older = new(TestIds.BtcUsdt, 0.0001m, null, At(1, 0), At(1, 0));
        var newer = older with { EventTime = At(2, 0) };
        DataResponse response = new(Guid.NewGuid(), h.Client.ClientId, TestIds.Binance, typeof(FundingRateUpdate), [newer, older], At(3, 0));
        h.Engine.OnResponse(response);
        Assert.Same(newer, h.Cache.FundingRate(TestIds.BtcUsdt));
        h.Engine.OnResponse(response with { Data = [older] });
        Assert.Same(newer, h.Cache.FundingRate(TestIds.BtcUsdt));
    }

    [Fact]
    public void Sequence_checks_cover_bars_marks_indexes_and_funding_before_cache_or_publication()
    {
        Harness h = new(new MarketDataServiceConfig { ValidateDataSequence = true });
        var key = TestIds.BtcUsdt;
        BusRecorder seen = h.Record("data.*");
        foreach (int i in new[] { 2, 1 })
        {
            h.Engine.Process(Close(Minutes(1), i));
            h.Engine.Process(new MarkPriceUpdate(key, Price.Parse("100"), At(i, 0), At(i, 0)));
            h.Engine.Process(new IndexPriceUpdate(key, Price.Parse("100"), At(i, 0), At(i, 0)));
            h.Engine.Process(new FundingRateUpdate(key, 0.01m, null, At(i, 0), At(i, 0)));
        }

        Assert.Equal(4, seen.Messages.Count);
        Assert.Equal(At(2, 0), h.Cache.Bar(Minutes(1))?.EventTime);
        Assert.Equal(At(2, 0), h.Cache.MarkPrice(key)?.EventTime);
        Assert.Equal(At(2, 0), h.Cache.IndexPrice(key)?.EventTime);
        Assert.Equal(At(2, 0), h.Cache.FundingRate(key)?.EventTime);
    }

    [Fact]
    public void Snapshot_batch_observes_the_rebuilt_book_once_and_validates_before_clear()
    {
        Harness h = new();
        var key = TestIds.BtcUsdt;
        var book = h.Cache.GetOrCreateOrderBook(key, BookType.L2);
        book.Apply(Quote("99", "101"));
        var order = TestOrders.Limit("bid", key, OrderSide.Buy, "1", "99");
        h.Cache.OwnOrders.Joined(order, 99m, book, TestOrders.T0);
        var clear = OrderBookDelta.Clear(key, 1, At(1, 0), At(1, 0));
        var bid = clear with { Action = BookAction.Add, Order = new BookOrder(OrderSide.Buy, Price.Parse("99"), Quantity.Parse("0.5"), 1) };
        OrderBookDeltas batch = new(key, [clear, bid], RecordFlags.Snapshot, 2, At(1, 0), At(1, 0));
        h.Engine.Process(batch);
        Assert.Equal(0.5m, h.Cache.OwnOrders.SizeAhead(order.ClientOrderId));
        Assert.Throws<ArgumentException>(() => h.Engine.Process(batch with { Deltas = [clear, bid with { MarketKey = TestIds.EthUsdt }] }));
        Assert.Equal(0.5m, book.BestBidSize?.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_new_depth_subscription_changes_the_book_type_after_release(bool snapshots)
    {
        Harness h = new();
        var key = TestIds.BtcUsdt;
        h.Execute(new SubscribeOrderBookDeltas(key, BookType.L1, 0, null, Guid.NewGuid(), TestOrders.T0));
        h.Engine.Process(Quote("95", "101"));
        h.Execute(new UnsubscribeOrderBookDeltas(key, null, Guid.NewGuid(), TestOrders.T0));
        if (snapshots)
        {
            h.Execute(new SubscribeOrderBookSnapshots(key, BookType.L2, 5, TimeSpan.FromSeconds(1), null, Guid.NewGuid(), TestOrders.T0));
        }
        else
        {
            h.Execute(new SubscribeOrderBookDeltas(key, BookType.L2, 0, null, Guid.NewGuid(), TestOrders.T0));
        }

        foreach (string price in new[] { "100", "99" })
        {
            h.Engine.Process(new OrderBookDelta(key, BookAction.Add, new BookOrder(OrderSide.Buy, Price.Parse(price), Quantity.Parse("2"), 1),
                RecordFlags.None, 1, TestOrders.T0, TestOrders.T0));
        }

        var book = h.Cache.OrderBook(key)!;
        Assert.Equal(BookType.L2, book.BookType);
        Assert.Equal(2, book.BidLevelCount);
        Assert.Equal(100m, book.BestBidPrice?.Value);
        Assert.Null(book.BestAskPrice);
    }

    [Fact]
    public void Reconnection_only_replays_upstream_subscriptions()
    {
        Harness h = new();
        h.Execute(new SubscribeBars(Minutes(5, CandleOrigin.Computed), null, Guid.NewGuid(), TestOrders.T0));
        h.Execute(new SubscribeOrderBookSnapshots(TestIds.BtcUsdt, BookType.L2, 5, TimeSpan.FromSeconds(1), null, Guid.NewGuid(), TestOrders.T0));
        h.Client.Subscriptions.Clear();
        h.Engine.Resubscribe(h.Client);
        Assert.Equal(2, h.Client.Subscriptions.Count);
        Assert.Single(h.Client.Subscriptions.OfType<SubscribeTradeTicks>());
        Assert.Single(h.Client.Subscriptions.OfType<SubscribeOrderBookDeltas>());
    }

    [Fact]
    public void Mark_candles_use_only_marks_and_have_zero_traded_volume()
    {
        Harness h = new();
        CandleSeries series = new(TestIds.BtcUsdt, new SamplingRule(3, SamplingMethod.Tick, PriceType.Mark), CandleOrigin.Computed);
        h.Execute(new SubscribeBars(series, null, Guid.NewGuid(), TestOrders.T0));
        Assert.IsType<SubscribeMarkPrices>(Assert.Single(h.Client.Subscriptions));
        h.Engine.Process(Quote("10", "20"));
        foreach (var price in new[] { "100", "103.50", "98.25" })
        {
            h.Engine.Process(new MarkPriceUpdate(TestIds.BtcUsdt, Price.Parse(price), TestOrders.T0, TestOrders.T0));
        }

        Bar result = Assert.Single(h.Cache.Bars(series));
        Assert.Equal((100m, 103.5m, 98.25m, 98.25m, 0m), (result.Open.Value, result.High.Value, result.Low.Value, result.Close.Value, result.Volume.Value));
        h.Execute(new UnsubscribeBars(series, null, Guid.NewGuid(), TestOrders.T0));
        Assert.IsType<UnsubscribeMarkPrices>(Assert.Single(h.Client.Unsubscriptions));
    }

    [Fact]
    public void Computed_timeframes_cannot_reconsume_local_bars_or_forming_revisions()
    {
        Harness h = new();
        CandleSeries five = Minutes(5, CandleOrigin.Computed);
        h.Execute(new SubscribeBars(Minutes(1), null, Guid.NewGuid(), TestOrders.T0));
        h.Execute(new SubscribeBars(five, null, Guid.NewGuid(), TestOrders.T0));
        h.Engine.Process(Close(Minutes(1), 1, "7") with { IsRevision = true });
        h.Engine.Process(Close(Minutes(1, CandleOrigin.Computed), 1, "4"));
        h.Engine.Process(Close(Minutes(1), 1, "2"));
        for (int minute = 2; minute <= 5; minute++) { h.Engine.Process(Close(Minutes(1), minute, "0")); }
        h.Clock.AdvanceAndRun(At(5, 0));
        Assert.Equal(2m, Assert.Single(h.Cache.Bars(five)).Volume.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Computed_windows_follow_a_single_compatible_source(bool ticks)
    {
        Harness h = new();
        var five = Minutes(5, CandleOrigin.Computed);
        h.Execute(new SubscribeBars(five, null, Guid.NewGuid(), TestOrders.T0));
        h.Engine.Process(Close(Minutes(2), 2, "50"));
        if (ticks)
        {
            h.Engine.Process(Trade("100", "3", At(0, 10)));
        }

        h.Engine.Process(Close(Minutes(1), 1, "1"));
        h.Engine.Process(Close(Minutes(1), 2, "2"));
        h.Engine.Process(new Bar(CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/second/30/last/provider"),
            Price.Parse("100"), Price.Parse("100"), Price.Parse("100"), Price.Parse("100"), Quantity.Parse("3"), At(2, 0), At(2, 0)));
        for (int minute = 3; minute <= 5; minute++) { h.Engine.Process(Close(Minutes(1), minute, "0")); }
        h.Clock.AdvanceAndRun(At(5, 0));
        Assert.Equal(3m, Assert.Single(h.Cache.Bars(five)).Volume.Value);
    }

    [Fact]
    public void Subscription_is_sent_to_the_client_of_the_instrument_venue()
    {
        Harness h = new();
        SubscribeQuoteTicks command = SubscribeQuotes();

        h.Execute(command);

        Assert.Same(command, Assert.Single(h.Client.Subscriptions));
        Assert.Equal(["data.quotes.BINANCE.BTCUSDT"], h.Engine.SubscribedTopics);
    }

    [Fact]
    public void Second_subscriber_to_the_same_stream_does_not_resubscribe_at_the_venue()
    {
        Harness h = new();

        h.Execute(SubscribeQuotes());
        h.Execute(SubscribeQuotes());

        Assert.Single(h.Client.Subscriptions);
    }

    [Fact]
    public void Venue_unsubscription_happens_only_when_the_last_subscriber_leaves()
    {
        Harness h = new();
        h.Execute(SubscribeQuotes());
        h.Execute(SubscribeQuotes());

        h.Execute(UnsubscribeQuotes());
        int afterFirst = h.Client.Unsubscriptions.Count;
        h.Execute(UnsubscribeQuotes());

        Assert.Equal(0, afterFirst);
        Assert.Single(h.Client.Unsubscriptions);
        Assert.Empty(h.Engine.SubscribedTopics);
    }

    [Fact]
    public void Unsubscribe_without_a_subscription_is_ignored()
    {
        Harness h = new();

        h.Execute(UnsubscribeQuotes());

        Assert.Empty(h.Client.Unsubscriptions);
    }

    [Fact]
    public void Explicit_client_id_wins_over_venue_routing()
    {
        Harness h = new();
        RecordingDataClient tardis = new(h.Services, null, "TARDIS");
        h.Engine.RegisterClient(tardis);

        h.Execute(SubscribeQuotes(new ClientId("TARDIS")));

        Assert.Empty(h.Client.Subscriptions);
        Assert.Single(tardis.Subscriptions);
    }

    [Fact]
    public void Default_client_serves_venues_without_their_own_client()
    {
        Harness h = new(registerClient: false);
        RecordingDataClient fallback = new(h.Services, null, "FALLBACK");
        h.Engine.RegisterDefaultClient(fallback);

        h.Execute(SubscribeQuotes());

        Assert.Single(fallback.Subscriptions);
    }

    [Fact]
    public void Subscription_without_any_client_is_remembered_but_goes_nowhere()
    {
        Harness h = new(registerClient: false);

        h.Execute(SubscribeQuotes());

        Assert.Empty(h.Client.Subscriptions);
        Assert.Single(h.Engine.SubscribedTopics);
    }

    [Fact]
    public void Registering_the_same_data_client_twice_is_an_error()
    {
        Harness h = new();

        Assert.Throws<InvalidOperationException>(() => h.Engine.RegisterClient(new RecordingDataClient(h.Services, TestIds.Binance)));
    }

    [Fact]
    public void Deregistered_client_loses_its_routing()
    {
        Harness h = new();

        h.Engine.DeregisterClient(h.Client);

        Assert.Null(h.Engine.ClientFor(null, TestIds.Binance));
        Assert.Empty(h.Engine.RegisteredClients);
    }

    [Fact]
    public void Quote_is_cached_before_it_is_published_on_its_topic()
    {
        Harness h = new();
        QuoteTick? cachedWhenHandled = null;
        h.Bus.Subscribe("data.quotes.BINANCE.BTCUSDT", _ => cachedWhenHandled = h.Cache.QuoteTick(TestIds.BtcUsdt));
        QuoteTick quote = Quote("49990.00", "50010.00");

        h.Client.Push(quote);

        Assert.Equal(quote, cachedWhenHandled);
        Assert.Equal(1, h.Engine.DataCount);
    }

    [Fact]
    public void Each_data_kind_is_published_on_its_own_topic_and_cached()
    {
        Harness h = new();
        BusRecorder all = h.Record("data.*");
        BusRecorder trades = h.Record("data.trades.BINANCE.BTCUSDT");
        BusRecorder bars = h.Record("data.bars.bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider");
        BusRecorder mark = h.Record("data.mark.BINANCE.BTCUSDT");
        BusRecorder index = h.Record("data.index.BINANCE.BTCUSDT");
        BusRecorder funding = h.Record("data.funding.BINANCE.BTCUSDT");
        BusRecorder status = h.Record("data.status.BINANCE.BTCUSDT");
        TradeTick trade = Trade("50000.00", "0.100", TestOrders.T0);
        CandleSeries candleSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider");
        Bar bar = new(candleSeries, Price.Parse("1.00"), Price.Parse("2.00"), Price.Parse("0.50"), Price.Parse("1.50"), Quantity.Parse("9.000"), TestOrders.T0, TestOrders.T0);
        MarkPriceUpdate markPrice = new(TestIds.BtcUsdt, Price.Parse("50001.00"), TestOrders.T0, TestOrders.T0);
        IndexPriceUpdate indexPrice = new(TestIds.BtcUsdt, Price.Parse("50002.00"), TestOrders.T0, TestOrders.T0);
        FundingRateUpdate fundingRate = new(TestIds.BtcUsdt, 0.0001m, null, TestOrders.T0, TestOrders.T0);
        InstrumentStatus halted = new(TestIds.BtcUsdt, MarketStatus.Halted, "maintenance", TestOrders.T0, TestOrders.T0);

        h.Engine.Process(trade);
        h.Engine.Process(bar);
        h.Engine.Process(markPrice);
        h.Engine.Process(indexPrice);
        h.Engine.Process(fundingRate);
        h.Engine.Process(halted);

        Assert.Equal(trade, Assert.Single(trades.Messages));
        Assert.Equal(bar, Assert.Single(bars.Messages));
        Assert.Same(markPrice, Assert.Single(mark.Messages));
        Assert.Same(indexPrice, Assert.Single(index.Messages));
        Assert.Same(fundingRate, Assert.Single(funding.Messages));
        Assert.Same(halted, Assert.Single(status.Messages));
        Assert.Equal(6, all.Messages.Count);
        Assert.Equal(trade, h.Cache.TradeTick(TestIds.BtcUsdt));
        Assert.Equal(bar, h.Cache.Bar(candleSeries));
        Assert.Same(markPrice, h.Cache.MarkPrice(TestIds.BtcUsdt));
        Assert.Same(indexPrice, h.Cache.IndexPrice(TestIds.BtcUsdt));
        Assert.Same(fundingRate, h.Cache.FundingRate(TestIds.BtcUsdt));
    }

    [Fact]
    public void Instrument_from_a_client_is_cached_and_reaches_both_exact_and_venue_wide_subscribers()
    {
        Harness h = new();
        BusRecorder exact = h.Record(Topics.Instrument(TestIds.EthUsdt));
        BusRecorder venueWide = h.Record(Topics.Instruments(TestIds.Binance));
        BusRecorder otherVenue = h.Record(Topics.Instruments(TestIds.Bybit));
        CurrencyPair instrument = TestInstruments.EthUsdt();

        h.Client.Push(instrument);

        Assert.Same(instrument, h.Cache.Instrument(TestIds.EthUsdt));
        Assert.Same(instrument, Assert.Single(exact.Messages));
        Assert.Same(instrument, Assert.Single(venueWide.Messages));
        Assert.Empty(otherVenue.Messages);
    }

    [Fact]
    public void Signal_and_custom_data_are_published_on_their_topics()
    {
        Harness h = new();
        BusRecorder signals = h.Record("signal.momentum");
        BusRecorder custom = h.Record(Topics.Custom(DataType.Of<NewsItem>()));
        var localized = DataType.Of<NewsItem>(new Dictionary<string, string> { ["lang"] = "en" });
        BusRecorder customWithMetadata = h.Record(Topics.Custom(localized));
        Signal signal = new("momentum", 0.75m, TestOrders.T0, TestOrders.T0);
        NewsItem news = new("hello", TestOrders.T0, TestOrders.T0);

        h.Engine.Process(signal);
        h.Engine.Process(news);
        h.Engine.ProcessCustom(localized, news);

        Assert.Same(signal, Assert.Single(signals.Messages));
        Assert.Same(news, Assert.Single(custom.Messages));
        Assert.Same(news, Assert.Single(customWithMetadata.Messages));
    }

    [Fact]
    public void Out_of_sequence_ticks_are_dropped_when_sequence_validation_is_on()
    {
        Harness h = new(new MarketDataServiceConfig { ValidateDataSequence = true });
        BusRecorder quotes = h.Record(Topics.Quotes(TestIds.BtcUsdt));

        h.Engine.Process(Quote("100.00", "100.10", At(0, 10)));
        h.Engine.Process(Quote("99.00", "99.10", At(0, 5)));
        h.Engine.Process(Quote("101.00", "101.10", At(0, 10)));

        Assert.Equal(2, quotes.Messages.Count);
        Assert.Equal(2, h.Cache.QuoteTickCount(TestIds.BtcUsdt));
        Assert.Equal(Price.Parse("101.00"), h.Cache.QuoteTick(TestIds.BtcUsdt)!.Value.Bid);
    }

    [Fact]
    public void Out_of_sequence_ticks_pass_when_sequence_validation_is_off()
    {
        Harness h = new();

        h.Engine.Process(Quote("100.00", "100.10", At(0, 10)));
        h.Engine.Process(Quote("99.00", "99.10", At(0, 5)));

        Assert.Equal(2, h.Cache.QuoteTickCount(TestIds.BtcUsdt));
    }

    [Fact]
    public void Revised_bar_is_dropped_unless_that_candle_series_is_subscribed()
    {
        Harness h = new();
        CandleSeries candleSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider");
        Bar revision = new(candleSeries, Price.Parse("1.00"), Price.Parse("2.00"), Price.Parse("0.50"), Price.Parse("1.50"), Quantity.Parse("9.000"), At(1, 0), At(1, 0), IsRevision: true);

        h.Engine.Process(revision);

        Assert.Equal(0, h.Cache.BarCount(candleSeries));
    }

    [Fact]
    public void Revised_bar_replaces_the_bar_with_the_same_timestamp_when_subscribed()
    {
        Harness h = new();
        CandleSeries candleSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider");
        h.Execute(new SubscribeBars(candleSeries, null, Guid.NewGuid(), TestOrders.T0));
        Bar original = new(candleSeries, Price.Parse("1.00"), Price.Parse("2.00"), Price.Parse("0.50"), Price.Parse("1.50"), Quantity.Parse("9.000"), At(1, 0), At(1, 0));
        Bar revision = original with { Close = Price.Parse("1.75"), IsRevision = true };

        h.Engine.Process(original);
        h.Engine.Process(revision);

        Assert.Equal(1, h.Cache.BarCount(candleSeries));
        Assert.Equal(Price.Parse("1.75"), h.Cache.Bar(candleSeries)!.Value.Close);
        Assert.IsType<SubscribeBars>(Assert.Single(h.Client.Subscriptions));
    }

    [Fact]
    public void Request_is_routed_and_its_response_is_cached_and_published_to_the_requester()
    {
        Harness h = new();
        RuntimeModuleId requester = new("Monitor-001");
        BusRecorder responses = h.Record(Topics.DataResponses(requester));
        TradeTick historical = Trade("48000.00", "0.500", At(0, 1));
        h.Client.RequestResult = [historical];
        RequestTradeTicks request = new(TestIds.BtcUsdt, null, null, 10, null, Guid.NewGuid(), TestOrders.T0) { Requester = requester };

        h.Bus.Send(Endpoints.MarketDataServiceRequest, request);

        Assert.Same(request, Assert.Single(h.Client.Requests));
        DataResponse response = Assert.IsType<DataResponse>(Assert.Single(responses.Messages));
        Assert.Equal(request.CommandId, response.CorrelationId);
        Assert.False(response.IsError);
        Assert.Equal(historical, h.Cache.TradeTick(TestIds.BtcUsdt));
        Assert.Equal(1, h.Engine.RequestCount);
        Assert.Equal(1, h.Engine.ResponseCount);
    }

    [Fact]
    public void Request_without_a_client_is_answered_with_an_error_response()
    {
        Harness h = new(registerClient: false);
        RuntimeModuleId requester = new("Monitor-001");
        BusRecorder responses = h.Record(Topics.DataResponses(requester));
        RequestTradeTicks request = new(TestIds.BtcUsdt, null, null, null, null, Guid.NewGuid(), TestOrders.T0) { Requester = requester };

        h.Bus.Send(Endpoints.MarketDataServiceRequest, request);

        DataResponse response = Assert.IsType<DataResponse>(Assert.Single(responses.Messages));
        Assert.True(response.IsError);
        Assert.Equal(request.CommandId, response.CorrelationId);
    }

    // Why: a client whose request throws was written to the log and nothing else. The runtimeModule that asked stayed in
    // _pendingRequests for the rest of the node's life, which in a document strategy is a warm-up that never completes.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Request_that_fails_in_the_client_is_answered_with_the_reason(bool failAsynchronously)
    {
        Harness h = new();
        RuntimeModuleId requester = new("Monitor-001");
        BusRecorder responses = h.Record(Topics.DataResponses(requester));
        h.Client.RequestFailure = new InvalidOperationException("the venue refused the history request");
        h.Client.FailAsynchronously = failAsynchronously;
        RequestTradeTicks request = new(TestIds.BtcUsdt, null, null, 10, null, Guid.NewGuid(), TestOrders.T0) { Requester = requester };

        h.Bus.Send(Endpoints.MarketDataServiceRequest, request);

        // An adapter that fails after its first await answers a moment later, on the tradingRuntime thread.
        for (int i = 0; i < 100 && responses.Messages.Count == 0; i++)
        {
            await Task.Delay(10);
        }

        DataResponse response = Assert.IsType<DataResponse>(Assert.Single(responses.Messages));
        Assert.Equal(request.CommandId, response.CorrelationId);
        Assert.True(response.IsError);
        Assert.Contains("the venue refused the history request", response.Error!, StringComparison.Ordinal);
        Assert.Empty(response.Data);
        Assert.Equal(1, h.Engine.ResponseCount);
    }

    [Fact]
    public void Client_without_history_support_answers_with_an_error_instead_of_silence()
    {
        Harness h = new();
        RuntimeModuleId requester = new("Monitor-001");
        BusRecorder responses = h.Record(Topics.DataResponses(requester));
        RequestBars request = new(CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider"), null, null, null, null, Guid.NewGuid(), TestOrders.T0) { Requester = requester };

        h.Bus.Send(Endpoints.MarketDataServiceRequest, request);

        DataResponse response = Assert.IsType<DataResponse>(Assert.Single(responses.Messages));
        Assert.True(response.IsError);
        Assert.Empty(response.Data);
    }

    [Fact]
    public void Internal_trade_bars_subscribe_to_trades_and_are_built_published_and_cached()
    {
        Harness h = new();
        CandleSeries candleSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/tick/2/last/computed");
        BusRecorder bars = h.Record(Topics.Bars(candleSeries));

        h.Execute(new SubscribeBars(candleSeries, null, Guid.NewGuid(), TestOrders.T0));
        h.Client.Push(Trade("100.00", "1.000", At(0, 1), "T-1"));
        h.Client.Push(Trade("101.00", "2.000", At(0, 2), "T-2"));

        // The venue is asked for trades, never for the internal bar type itself.
        Assert.IsType<SubscribeTradeTicks>(Assert.Single(h.Client.Subscriptions));
        Bar bar = Assert.IsType<Bar>(Assert.Single(bars.Messages));
        Assert.Equal((Price.Parse("100.00"), Price.Parse("101.00"), Price.Parse("100.00"), Price.Parse("101.00"), Quantity.Parse("3.000")), (bar.Open, bar.High, bar.Low, bar.Close, bar.Volume));
        Assert.Equal(bar, h.Cache.Bar(candleSeries));
    }

    [Fact]
    public void An_imbalance_candle_series_is_answered_rather_than_refused()
    {
        // R2.12: these kinds were named in the model and threw when asked for, which is the worst of the three states -
        // a caller could write the bar type down and the engine would not serve it.
        Harness h = new();
        CandleSeries candleSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/tickimbalance/2/last/computed");
        BusRecorder bars = h.Record(Topics.Bars(candleSeries));

        h.Execute(new SubscribeBars(candleSeries, null, Guid.NewGuid(), TestOrders.T0));
        h.Client.Push(Trade("100.00", "1.000", At(0, 1), "T-1"));
        h.Client.Push(Trade("101.00", "2.000", At(0, 2), "T-2"));

        Assert.IsType<SubscribeTradeTicks>(Assert.Single(h.Client.Subscriptions));
        Bar bar = Assert.IsType<Bar>(Assert.Single(bars.Messages));
        Assert.Equal(Quantity.Parse("3.000"), bar.Volume);
        Assert.Equal(bar, h.Cache.Bar(candleSeries));
    }

    [Fact]
    public void A_runs_candle_series_is_answered_too()
    {
        Harness h = new();
        CandleSeries candleSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/volumeruns/3/last/computed");
        BusRecorder bars = h.Record(Topics.Bars(candleSeries));

        h.Execute(new SubscribeBars(candleSeries, null, Guid.NewGuid(), TestOrders.T0));
        h.Client.Push(Trade("100.00", "2.000", At(0, 1), "T-1"));
        h.Client.Push(Trade("100.00", "2.000", At(0, 2), "T-2"));

        Assert.Single(bars.Messages);
    }

    [Theory]
    [MemberData(nameof(EveryAggregation))]
    public void Every_aggregation_the_model_names_can_be_built(SamplingMethod aggregation)
    {
        // The guard behind R2.12: a kind a caller can name has to be one the engine serves. A new member of the enum
        // that nothing aggregates fails here rather than at whoever asks for it first.
        Harness h = new();
        CandleSeries candleSeries = new(TestIds.BtcUsdt, new SamplingRule(2, aggregation, PriceType.Last), CandleOrigin.Computed);

        h.Execute(new SubscribeBars(candleSeries, null, Guid.NewGuid(), TestOrders.T0));

        Assert.NotEmpty(h.Client.Subscriptions);
    }

    public static TheoryData<SamplingMethod> EveryAggregation()
    {
        TheoryData<SamplingMethod> data = new();
        foreach (SamplingMethod aggregation in Enum.GetValues<SamplingMethod>())
        {
            data.Add(aggregation);
        }

        return data;
    }

    [Fact]
    public void Internal_quote_bars_subscribe_to_quotes_and_ignore_trades()
    {
        Harness h = new();
        CandleSeries candleSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/tick/2/bid/computed");
        BusRecorder bars = h.Record(Topics.Bars(candleSeries));

        h.Execute(new SubscribeBars(candleSeries, null, Guid.NewGuid(), TestOrders.T0));
        h.Client.Push(Trade("500.00", "1.000", At(0, 1)));
        h.Client.Push(Quote("100.00", "100.10", At(0, 1)));
        h.Client.Push(Trade("500.00", "1.000", At(0, 2), "T-2"));
        h.Client.Push(Quote("99.00", "99.10", At(0, 2)));

        Assert.IsType<SubscribeQuoteTicks>(Assert.Single(h.Client.Subscriptions));
        Bar bar = Assert.IsType<Bar>(Assert.Single(bars.Messages));
        Assert.Equal((Price.Parse("100.00"), Price.Parse("99.00")), (bar.Open, bar.Close));
    }

    [Fact]
    public void Internal_time_bars_are_closed_by_the_clock()
    {
        Harness h = new();
        CandleSeries candleSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/computed");
        BusRecorder bars = h.Record(Topics.Bars(candleSeries));
        h.Execute(new SubscribeBars(candleSeries, null, Guid.NewGuid(), TestOrders.T0));

        h.Client.Push(Trade("100.00", "1.000", At(0, 10), "T-1"));
        h.Client.Push(Trade("98.00", "1.000", At(0, 20), "T-2"));
        h.Clock.AdvanceAndRun(At(1, 0));

        Bar bar = Assert.IsType<Bar>(Assert.Single(bars.Messages));
        Assert.Equal((Price.Parse("100.00"), Price.Parse("98.00"), At(1, 0)), (bar.Open, bar.Low, bar.EventTime));
    }

    [Fact]
    public void Unsubscribing_internal_bars_stops_the_aggregator_and_releases_the_tick_stream()
    {
        Harness h = new();
        CandleSeries candleSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/computed");
        BusRecorder bars = h.Record(Topics.Bars(candleSeries));
        h.Execute(new SubscribeBars(candleSeries, null, Guid.NewGuid(), TestOrders.T0));
        h.Client.Push(Trade("100.00", "1.000", At(0, 10)));

        h.Execute(new UnsubscribeBars(candleSeries, null, Guid.NewGuid(), TestOrders.T0));
        h.Clock.AdvanceAndRun(At(1, 0));

        Assert.IsType<UnsubscribeTradeTicks>(Assert.Single(h.Client.Unsubscriptions));
        Assert.Empty(bars.Messages);
        Assert.Equal(0, h.Clock.TimerCount);
    }

    [Fact]
    public void Tick_stream_shared_with_an_runtimeModule_survives_the_end_of_internal_bars()
    {
        Harness h = new();
        CandleSeries candleSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/tick/2/last/computed");
        h.Execute(new SubscribeTradeTicks(TestIds.BtcUsdt, null, Guid.NewGuid(), TestOrders.T0));
        h.Execute(new SubscribeBars(candleSeries, null, Guid.NewGuid(), TestOrders.T0));

        h.Execute(new UnsubscribeBars(candleSeries, null, Guid.NewGuid(), TestOrders.T0));

        Assert.Single(h.Client.Subscriptions);
        Assert.Empty(h.Client.Unsubscriptions);
    }

    [Fact]
    public void Internal_bars_for_an_instrument_missing_from_the_cache_are_not_started()
    {
        Harness h = new();
        CandleSeries candleSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT/tick/2/last/computed");

        h.Execute(new SubscribeBars(candleSeries, null, Guid.NewGuid(), TestOrders.T0));

        Assert.Empty(h.Client.Subscriptions);
    }

    [Fact]
    public void External_minute_bars_feed_a_larger_internal_time_bar()
    {
        Harness h = new();
        CandleSeries fiveMinutes = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/5/last/computed");
        CandleSeries oneMinute = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider");
        BusRecorder bars = h.Record(Topics.Bars(fiveMinutes));
        h.Execute(new SubscribeBars(fiveMinutes, null, Guid.NewGuid(), TestOrders.T0));

        h.Engine.Process(new Bar(oneMinute, Price.Parse("10.00"), Price.Parse("12.00"), Price.Parse("9.00"), Price.Parse("11.00"), Quantity.Parse("1.000"), At(1, 0), At(1, 0)));
        h.Engine.Process(new Bar(oneMinute, Price.Parse("11.00"), Price.Parse("15.00"), Price.Parse("10.00"), Price.Parse("14.00"), Quantity.Parse("2.000"), At(2, 0), At(2, 0)));
        var unchanged = Price.Parse("14.00");
        for (int minute = 3; minute <= 5; minute++)
        {
            h.Engine.Process(new Bar(oneMinute, unchanged, unchanged, unchanged, unchanged, Quantity.Parse("0.000"),
                At(minute, 0), At(minute, 0)));
        }
        h.Clock.AdvanceAndRun(At(5, 0));

        Bar bar = Assert.IsType<Bar>(Assert.Single(bars.Messages));
        Assert.Equal((Price.Parse("10.00"), Price.Parse("15.00"), Price.Parse("9.00"), Price.Parse("14.00"), Quantity.Parse("3.000")), (bar.Open, bar.High, bar.Low, bar.Close, bar.Volume));
    }

    [Fact]
    public void Book_deltas_build_the_cached_book_and_are_published_as_a_batch()
    {
        Harness h = new();
        BusRecorder deltas = h.Record(Topics.BookDeltas(TestIds.BtcUsdt));
        h.Execute(new SubscribeOrderBookDeltas(TestIds.BtcUsdt, BookType.L2, 0, null, Guid.NewGuid(), TestOrders.T0));
        OrderBookDelta bid = new(TestIds.BtcUsdt, BookAction.Add, new BookOrder(OrderSide.Buy, Price.Parse("49990.00"), Quantity.Parse("2.000"), 1), RecordFlags.None, 1, TestOrders.T0, TestOrders.T0);
        OrderBookDelta ask = new(TestIds.BtcUsdt, BookAction.Add, new BookOrder(OrderSide.Sell, Price.Parse("50010.00"), Quantity.Parse("3.000"), 2), RecordFlags.Last, 2, TestOrders.T0, TestOrders.T0);

        h.Client.Push(bid);
        h.Client.Push(ask);

        OrderBook book = h.Cache.OrderBook(TestIds.BtcUsdt)!;
        Assert.Equal(Price.Parse("49990.00"), book.BestBidPrice);
        Assert.Equal(Price.Parse("50010.00"), book.BestAskPrice);
        Assert.Equal(20.00m, book.Spread);
        Assert.Equal(2, deltas.Messages.Count);
        Assert.Equal(bid, Assert.Single(Assert.IsType<OrderBookDeltas>(deltas.Messages[0]).Deltas));
    }

    [Fact]
    public void Book_snapshots_are_published_on_a_timer_from_the_delta_fed_book()
    {
        Harness h = new();
        BusRecorder snapshots = h.Record(Topics.BookSnapshots(TestIds.BtcUsdt));
        h.Execute(new SubscribeOrderBookSnapshots(TestIds.BtcUsdt, BookType.L2, 10, TimeSpan.FromSeconds(1), null, Guid.NewGuid(), TestOrders.T0));
        h.Client.Push(new OrderBookDelta(TestIds.BtcUsdt, BookAction.Add, new BookOrder(OrderSide.Buy, Price.Parse("49990.00"), Quantity.Parse("2.000"), 1), RecordFlags.None, 1, TestOrders.T0, TestOrders.T0));

        h.Clock.AdvanceAndRun(At(0, 2));

        // Snapshots are local; the venue only ever sees a delta subscription.
        Assert.IsType<SubscribeOrderBookDeltas>(Assert.Single(h.Client.Subscriptions));
        Assert.Equal(2, snapshots.Messages.Count);
        Assert.Equal(Price.Parse("49990.00"), Assert.IsType<OrderBook>(snapshots.Messages[0]).BestBidPrice);
    }

    [Fact]
    public void Unsubscribing_snapshots_stops_the_timer_and_the_delta_feed()
    {
        Harness h = new();
        h.Execute(new SubscribeOrderBookSnapshots(TestIds.BtcUsdt, BookType.L2, 10, TimeSpan.FromSeconds(1), null, Guid.NewGuid(), TestOrders.T0));

        h.Execute(new UnsubscribeOrderBookSnapshots(TestIds.BtcUsdt, null, Guid.NewGuid(), TestOrders.T0));

        Assert.Equal(0, h.Clock.TimerCount);
        Assert.IsType<UnsubscribeOrderBookDeltas>(Assert.Single(h.Client.Unsubscriptions));
    }

    [Fact]
    public void Resubscribe_replays_every_active_subscription_of_that_client()
    {
        Harness h = new();
        SubscribeQuoteTicks quotes = SubscribeQuotes();
        SubscribeTradeTicks trades = new(TestIds.BtcUsdt, null, Guid.NewGuid(), TestOrders.T0);
        SubscribeTradeTicks dropped = new(TestIds.EthUsdt, null, Guid.NewGuid(), TestOrders.T0);
        h.Execute(quotes);
        h.Execute(trades);
        h.Execute(dropped);
        h.Execute(new UnsubscribeTradeTicks(TestIds.EthUsdt, null, Guid.NewGuid(), TestOrders.T0));
        h.Client.Subscriptions.Clear();

        h.Engine.Resubscribe(h.Client);

        Assert.Equal(new SubscribeCommand[] { quotes, trades }, h.Client.Subscriptions);
    }

    [Fact]
    public void Engine_lifecycle_drives_its_clients_and_reset_forgets_subscriptions()
    {
        Harness h = new();
        h.Execute(SubscribeQuotes());

        h.Engine.Start();
        ComponentState afterStart = h.Client.State;
        h.Engine.Stop();
        ComponentState afterStop = h.Client.State;
        h.Engine.Reset();

        Assert.Equal(ComponentState.Running, afterStart);
        Assert.Equal(ComponentState.Stopped, afterStop);
        Assert.Empty(h.Engine.SubscribedTopics);
        Assert.Equal(0, h.Engine.CommandCount);
    }

    [Fact]
    public void Message_that_is_not_a_data_command_is_ignored()
    {
        Harness h = new();

        h.Execute("noise");

        Assert.Empty(h.Client.Subscriptions);
        Assert.Equal(1, h.Engine.CommandCount);
    }

    private sealed record NewsItem(string Headline, UnixNanos EventTime, UnixNanos CreatedTime) : CustomData(EventTime, CreatedTime);

    [Fact]
    public void Failed_aggregation_can_be_retried_without_a_phantom_subscriber()
    {
        Harness h = new();
        var series = CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT/tick/2/last/computed");
        h.Execute(new SubscribeBars(series, null, Guid.NewGuid(), TestOrders.T0));
        Assert.Empty(h.Engine.SubscribedTopics);
        h.Cache.AddInstrument(TestInstruments.EthUsdt());
        h.Execute(new SubscribeBars(series, null, Guid.NewGuid(), TestOrders.T0));
        Assert.IsType<SubscribeTradeTicks>(Assert.Single(h.Client.Subscriptions));
        h.Execute(new UnsubscribeBars(series, null, Guid.NewGuid(), TestOrders.T0));
        Assert.Empty(h.Engine.SubscribedTopics);
        Assert.Single(h.Client.Unsubscriptions);
    }

    [Theory]
    [InlineData(PriceType.Last)]
    [InlineData(PriceType.Mark)]
    [InlineData(PriceType.Bid)]
    public void The_original_source_receives_the_last_release(PriceType price)
    {
        Harness h = new();
        var alternate = new RecordingDataClient(h.Services, TestIds.Binance, "SECOND");
        h.Engine.RegisterClient(alternate);
        CandleSeries series = new(TestIds.BtcUsdt, new SamplingRule(2, SamplingMethod.Tick, price), CandleOrigin.Computed);
        h.Execute(new SubscribeBars(series, alternate.ClientId, Guid.NewGuid(), TestOrders.T0));
        h.Execute(new SubscribeBars(series, null, Guid.NewGuid(), TestOrders.T0));
        h.Execute(new UnsubscribeBars(series, alternate.ClientId, Guid.NewGuid(), TestOrders.T0));
        Assert.Empty(alternate.Unsubscriptions);
        h.Execute(new UnsubscribeBars(series, null, Guid.NewGuid(), TestOrders.T0));
        Assert.Equal(alternate.ClientId, Assert.Single(alternate.Unsubscriptions).ClientId);
        Assert.Empty(h.Client.Unsubscriptions);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("reset")]
    [InlineData("dispose")]
    public void Local_market_timers_have_the_lifetime_of_the_service(string action)
    {
        Harness h = new();
        if (action == "stop")
        {
            h.Engine.Start();
        }

        h.Execute(new SubscribeBars(Minutes(5, CandleOrigin.Computed), null, Guid.NewGuid(), TestOrders.T0));
        h.Execute(new SubscribeOrderBookSnapshots(TestIds.BtcUsdt, BookType.L2, 5, TimeSpan.FromSeconds(1), null, Guid.NewGuid(), TestOrders.T0));
        Assert.Equal(2, h.Clock.TimerCount);
        if (action == "reset")
        {
            h.Engine.Reset();
        }
        else if (action == "stop")
        {
            h.Engine.Stop();
            Assert.Empty(h.Clock.TimerNames);
            h.Engine.Start();
            Assert.Equal(2, h.Clock.TimerCount);
            h.Engine.Stop();
        }
        else
        {
            h.Engine.Dispose();
        }

        Assert.Empty(h.Clock.TimerNames);
        h.Clock.AdvanceAndRun(At(6, 0));
        Assert.Equal(0, h.Engine.DataCount);
    }

    [Fact]
    public void New_aggregators_start_with_the_next_input_even_when_added_by_a_bar_handler()
    {
        Harness h = new();
        CandleSeries Series(int step) => new(TestIds.BtcUsdt, new SamplingRule(step, SamplingMethod.Tick, PriceType.Last), CandleOrigin.Computed);
        h.Execute(new SubscribeBars(Series(1), null, Guid.NewGuid(), TestOrders.T0));
        h.Bus.Subscribe(Topics.Bars(Series(1)), _ =>
        {
            if (h.Engine.DataCount == 2)
            {
                h.Execute(new SubscribeBars(Series(2), null, Guid.NewGuid(), TestOrders.T0));
            }
        });
        var bars = h.Record(Topics.Bars(Series(2)));
        h.Engine.Process(Trade("10", "1", At(0, 1)));
        h.Engine.Process(Trade("20", "2", At(0, 2)));
        Assert.Empty(bars.Messages);
        h.Engine.Process(Trade("30", "4", At(0, 3)));
        var closed = Assert.IsType<Bar>(Assert.Single(bars.Messages));
        Assert.Equal(20m, closed.Open.Value);
        Assert.Equal(6m, closed.Volume.Value);
    }

    private sealed class FailingHistory(TradingRuntimeServices services, Func<Task> respond)
        : DataClientBase(new ClientId("history"), TestIds.Binance, services)
    {
        public override Task RequestAsync(RequestCommand command, CancellationToken ct) => respond();
    }

    [Theory]
    [InlineData("sync")]
    [InlineData("cancelled")]
    [InlineData("pending")]
    public async Task History_failures_return_one_correlated_error(string mode)
    {
        Harness h = new(registerClient: false);
        TaskCompletionSource pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new FailingHistory(h.Services, () => mode switch
        {
            "sync" => throw new InvalidOperationException("history unavailable"),
            "cancelled" => Task.FromCanceled(new CancellationToken(true)),
            _ => pending.Task,
        });
        h.Engine.RegisterClient(client);
        RuntimeModuleId requester = new("Monitor-001");
        TaskCompletionSource<DataResponse> reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Bus.Subscribe(Topics.DataResponses(requester), value => reply.TrySetResult((DataResponse)value));
        RequestTradeTicks request = new(TestIds.BtcUsdt, null, null, 10, client.ClientId, Guid.NewGuid(), TestOrders.T0) { Requester = requester };
        h.Bus.Send(Endpoints.MarketDataServiceRequest, request);
        if (mode == "pending")
        {
            Assert.False(reply.Task.IsCompleted);
            pending.SetCanceled();
        }

        DataResponse response = await reply.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(request.CommandId, response.CorrelationId);
        Assert.True(response.IsError);
        Assert.Contains(mode == "sync" ? "history unavailable" : "Canceled", response.Error!, StringComparison.Ordinal);
        Assert.Empty(response.Data);
        Assert.Equal(1, h.Engine.ResponseCount);
    }

    [Fact]
    public void Disposing_engines_releases_handlers_but_preserves_replacement_endpoints()
    {
        Harness h = new();
        var portfolio = new Bytex.Core.Portfolios.Portfolio(h.Cache, h.Bus);
        var orders = new OrderCoordinator(h.Bus, h.Cache);
        var policy = new OrderPolicy(h.Bus, h.Cache, portfolio);
        Assert.NotEmpty(h.Bus.Topics);
        Assert.Equal(8, h.Bus.Endpoints.Count);
        bool received = false;
        h.Bus.Register(Endpoints.OrderCoordinatorExecute, _ => received = true);
        policy.Dispose();
        orders.Dispose();
        portfolio.Dispose();
        h.Engine.Dispose();
        Assert.Empty(h.Bus.Topics);
        Assert.Equal(Endpoints.OrderCoordinatorExecute, Assert.Single(h.Bus.Endpoints));
        h.Bus.Send(Endpoints.OrderCoordinatorExecute, new object());
        Assert.True(received);
    }

    [Fact]
    public void Issue2932_A_late_trade_only_contributes_to_windows_still_open()
    {
        Harness h = new();
        var one = Minutes(1, CandleOrigin.Computed);
        var five = Minutes(5, CandleOrigin.Computed);
        foreach (var s in new[] { one, five }) { h.Execute(new SubscribeBars(s, null, Guid.NewGuid(), TestOrders.T0)); }
        h.Client.Push(Trade("100", "1", At(0, 10), "first"));
        h.Clock.AdvanceAndRun(At(1, 0));
        h.Client.Push(Trade("90", "3", At(0, 59), "late"));
        h.Client.Push(Trade("101", "2", At(1, 0), "next"));
        h.Clock.AdvanceAndRun(At(2, 0));
        Bar next = h.Cache.Bar(one)!.Value;
        Assert.Equal((101m, 2m), (next.Open.Value, next.Volume.Value));
        h.Clock.AdvanceAndRun(At(5, 0));
        Bar longer = h.Cache.Bar(five)!.Value;
        Assert.Equal((90m, 6m), (longer.Low.Value, longer.Volume.Value));
    }

    [Fact]
    public void Issue2945_Old_timer_cannot_discard_the_restarted_candle()
    {
        Harness h = new();
        List<Bar> bars = [];
        TimeBarAggregator a = new(TestInstruments.BtcUsdt(), Minutes(1, CandleOrigin.Computed), bars.Add, h.Clock);
        a.Start();
        var pending = Assert.Single(h.Clock.AdvanceTime(At(1, 0)));
        a.Stop();
        a.Start();
        a.HandleTradeTick(Trade("101", "2", At(1, 1)));
        pending.Handle();
        h.Clock.AdvanceAndRun(At(2, 0));
        Assert.Equal(0, a.Incomplete);
        Assert.Equal(2m, Assert.Single(bars).Volume.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue2951_Final_history_supersedes_a_cached_revision_in_place(bool afterNext)
    {
        Harness h = new();
        var series = Minutes(1);
        h.Execute(new SubscribeBars(series, null, Guid.NewGuid(), TestOrders.T0));
        h.Engine.Process(Close(series, 1) with { IsRevision = true });
        Assert.True(h.Cache.Bar(series)!.Value.IsRevision);
        if (afterNext) { h.Engine.Process(Close(series, 2)); }
        DataResponse response = new(Guid.NewGuid(), h.Client.ClientId, TestIds.Binance, typeof(Bar),
            [Close(series, 1, "5")], At(4, 0));
        h.Engine.OnResponse(response);
        h.Engine.OnResponse(response);
        var bars = h.Cache.Bars(series);
        Assert.Equal(afterNext ? 2 : 1, bars.Count);
        Assert.False(bars[^1].IsRevision);
        Assert.Equal(5m, bars[^1].Volume.Value);
    }

    private static OrderBookDepth Frame(int second, string bid) =>
        new(TestIds.BtcUsdt, [new(Price.Parse(bid), Quantity.Parse("1"))], [],
            RecordFlags.Snapshot, (ulong)second, At(0, second), At(0, second));

    [Fact]
    public void Issue2934_Queued_snapshot_belongs_to_the_original_subscription()
    {
        Harness h = new();
        var id = TestIds.BtcUsdt;
        void Watch(int seconds) => h.Execute(new SubscribeOrderBookSnapshots(id, BookType.L2, 5,
            TimeSpan.FromSeconds(seconds), null, Guid.NewGuid(), h.Clock.Timestamp));
        h.Client.Push(Frame(0, "90"));
        var snapshots = h.Record(Topics.BookSnapshots(id));
        Watch(1);
        var queued = Assert.Single(h.Clock.AdvanceTime(At(0, 1)));
        h.Execute(new UnsubscribeOrderBookSnapshots(id, null, Guid.NewGuid(), h.Clock.Timestamp));
        Watch(5);
        queued.Handle();
        Assert.Empty(snapshots.Messages);
        h.Clock.AdvanceAndRun(At(0, 6));
        Assert.Single(snapshots.Messages);
    }

    [Fact]
    public void Issue3346_Timed_snapshot_only_publishes_the_latest_frame_at_its_deadline()
    {
        Harness h = new();
        var id = TestIds.BtcUsdt;
        var snapshots = h.Record(Topics.BookSnapshots(id));
        var depth = h.Record($"data.book.depth.{id.Venue}.{id.Symbol}");
        h.Execute(new SubscribeOrderBookSnapshots(id, BookType.L2, 5, TimeSpan.FromSeconds(5), null, Guid.NewGuid(), TestOrders.T0));
        h.Client.Push(Frame(1, "90"));
        h.Client.Push(Frame(2, "91"));
        Assert.Empty(snapshots.Messages);
        Assert.Equal(2, depth.Messages.Count);
        h.Clock.AdvanceAndRun(At(0, 5));
        Assert.Equal(91m, Assert.IsType<OrderBook>(Assert.Single(snapshots.Messages)).BestBidPrice!.Value.Value);
    }

    [Fact]
    public void Issue3346_Raw_depth_is_independent_of_timed_subscriber_lifetime()
    {
        Harness h = new();
        var id = TestIds.BtcUsdt;
        var frames = h.Record($"data.book.depth.{id.Venue}.{id.Symbol}");
        h.Client.Push(Frame(1, "90"));
        Assert.Single(frames.Messages);
        h.Execute(new SubscribeOrderBookSnapshots(id, BookType.L2, 5, TimeSpan.FromSeconds(5), null, Guid.NewGuid(), h.Clock.Timestamp));
        h.Client.Push(Frame(2, "91"));
        Assert.Equal(2, frames.Messages.Count);
        h.Execute(new UnsubscribeOrderBookSnapshots(id, null, Guid.NewGuid(), h.Clock.Timestamp));
        h.Client.Push(Frame(3, "92"));
        Assert.Equal(3, frames.Messages.Count);
    }

    [Fact]
    public void Issue3346_Late_frames_during_restart_cannot_bypass_the_snapshot_interval()
    {
        Harness h = new();
        var id = TestIds.BtcUsdt;
        h.Engine.Start();
        var snapshots = h.Record(Topics.BookSnapshots(id));
        h.Execute(new SubscribeOrderBookSnapshots(id, BookType.L2, 5, TimeSpan.FromSeconds(5), null, Guid.NewGuid(), h.Clock.Timestamp));
        h.Client.Push(Frame(1, "90"));
        h.Engine.Stop();
        h.Client.Push(Frame(2, "91"));
        Assert.Empty(snapshots.Messages);
        h.Clock.AdvanceAndRun(At(0, 3));
        h.Engine.Start();
        h.Client.Push(Frame(4, "92"));
        h.Clock.AdvanceAndRun(At(0, 7));
        Assert.Empty(snapshots.Messages);
        h.Clock.AdvanceAndRun(At(0, 8));
        Assert.Equal(92m, Assert.IsType<OrderBook>(Assert.Single(snapshots.Messages)).BestBidPrice!.Value.Value);
    }
}
