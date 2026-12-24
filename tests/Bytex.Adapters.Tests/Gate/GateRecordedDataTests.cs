using Bytex.Adapters.Gate;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Gate;

public sealed class GateRecordedDataTests
{
    private static readonly MarketKey _btc = GateVenue.ToMarketKey("BTC_USDT");
    private static readonly CandleSeries _series = new(_btc, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last), CandleOrigin.Provider);

    private sealed class Fixture : IDisposable
    {
        private readonly TestTradingRuntime _runtime = new();
        public Fixture(GateProductType product = GateProductType.Futures)
        {
            GateDataClientConfig config = new()
            {
                ProductType = product, HandleRevisedBars = true, BaseUrlHttp = OfflineVenue.Origin,
                ApiKey = "fixture", ApiSecret = "fixture",
            };
            Client = new GateDataClientFactory().Create(new ClientId("GATE"), config, _runtime.Services);
            Client.AttachSink(Sink);
            Http = OfflineVenue.Read<GateHttp>(Client, "_http");
            Venue = OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(Http, "_http"));
            Venue.Reply = _ => product switch
            {
                GateProductType.Futures => GatePayloads.FuturesContracts,
                GateProductType.Delivery => GatePayloads.DeliveryContracts,
                _ => GatePayloads.CurrencyPairs,
            };
            Messages = OfflineVenue.Delegate<Func<string, Task>>(Client, "HandleMessageAsync");
        }

        public IDataClient Client { get; }
        public RecordingDataSink Sink { get; } = new();
        public GateHttp Http { get; }
        public OfflineVenue Venue { get; }
        public Func<string, Task> Messages { get; }
        public InstrumentProviderBase Instruments => OfflineVenue.Read<InstrumentProviderBase>(Client, "_instruments");
        public void Dispose()
        {
            Client.Dispose();
            _runtime.Dispose();
        }
    }

    [Theory]
    [InlineData("sellable")]
    [InlineData("untradable")]
    public async Task Single_pair_loading_honors_the_bilateral_trading_filter(string status)
    {
        using Fixture f = new(GateProductType.Spot);
        f.Venue.Reply = _ => GatePayloads.CurrencyPair.Replace("tradable", status, StringComparison.Ordinal);
        await f.Instruments.LoadAsync(_btc, CancellationToken.None);
        Assert.Empty(f.Instruments.GetAll());
        f.Venue.Reply = _ => GatePayloads.CurrencyPair;
        await f.Instruments.LoadAsync(_btc, CancellationToken.None);
        Assert.Equal(_btc, Assert.Single(f.Instruments.GetAll()).Id);
    }

    [Fact]
    public async Task Declared_places_preserve_coarse_ticks_and_bound_high_precision()
    {
        using Fixture f = new(GateProductType.Spot);
        f.Venue.Reply = _ => GatePayloads.CurrencyPair.Replace("\"amount_precision\":6", "\"amount_precision\":20", StringComparison.Ordinal)
            .Replace("\"precision\":1", "\"precision\":-2", StringComparison.Ordinal);
        await f.Instruments.LoadAsync(_btc, CancellationToken.None);
        var pair = Assert.Single(f.Instruments.GetAll());
        Assert.Equal(new Price(100m, 0), pair.PriceIncrement);
        Assert.Equal(new Quantity(.000000000000000001m, 18), pair.SizeIncrement);
    }

    [Fact]
    public async Task Empty_forward_windows_do_not_end_candle_history()
    {
        using Fixture f = new(GateProductType.Spot);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        const long first = 1790349960L;
        int n = 0;
        f.Venue.Reply = _ => ++n == 1 ? "[]" : GatePayloads.SpotCandles;
        var bars = await GateHistory.FetchBarsAsync(f.Http, f.Instruments.Find(_btc)!, _series,
            UnixNanos.FromSeconds(first - 60000), UnixNanos.FromSeconds(first + 180), null, UnixNanos.FromSeconds(first + 240));
        Assert.Equal(2, n);
        Assert.Equal(UnixNanos.FromSeconds(first + 60), bars[0].EventTime);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Mark_and_funding_subscriptions_release_the_shared_ticker_only_once(bool markFirst)
    {
        using Fixture f = new();
        var now = TestTradingRuntime.Now;
        var subs = OfflineVenue.Read<Dictionary<string, (string Channel, IReadOnlyList<string> Payload)>>(f.Client, "_subscriptions");
        await f.Client.SubscribeAsync(Commands.Mark(_btc), CancellationToken.None);
        await f.Client.SubscribeAsync(new SubscribeFundingRates(_btc, null, Guid.NewGuid(), now), CancellationToken.None);
        var ticker = Assert.Single(subs).Value;
        Assert.Equal("futures.tickers", ticker.Channel);
        Assert.Equal("BTC_USDT", Assert.Single(ticker.Payload));
        UnsubscribeCommand mark = new UnsubscribeMarkPrices(_btc, null, Guid.NewGuid(), now);
        UnsubscribeCommand funding = new UnsubscribeFundingRates(_btc, null, Guid.NewGuid(), now);
        await f.Client.UnsubscribeAsync(markFirst ? mark : funding, CancellationToken.None);
        await f.Client.UnsubscribeAsync(markFirst ? mark : funding, CancellationToken.None);
        var retained = Assert.Single(subs).Value;
        Assert.Equal(ticker.Channel, retained.Channel);
        Assert.Equal("BTC_USDT", Assert.Single(retained.Payload));
        await f.Client.UnsubscribeAsync(markFirst ? funding : mark, CancellationToken.None);
        Assert.Empty(subs);
    }

    [Fact]
    public async Task Funding_respects_subsecond_bounds_before_selecting_the_earliest_settlements()
    {
        using Fixture f = new();
        f.Venue.Reply = _ => """
            [{"t":1700000000,"r":"0.5"},{"t":1699999999,"r":"0.4"},{"t":1699999998,"r":"0.3"},
             {"t":1699999997,"r":"0.2"},{"t":1699999996,"r":"0.1"}]
            """;
        await f.Client.RequestAsync(Commands.RequestFundingRates(_btc, UnixNanos.FromSeconds(1699999996).AddNanos(1),
            UnixNanos.FromSeconds(1699999999), 2), CancellationToken.None);
        var rates = (await f.Sink.NextResponseAsync()).Data.Cast<FundingRateUpdate>();
        Assert.Equal([UnixNanos.FromSeconds(1699999997), UnixNanos.FromSeconds(1699999998)], rates.Select(r => r.EventTime));
        await f.Client.RequestAsync(Commands.RequestFundingRates(_btc, null, TestTradingRuntime.Now, 1), CancellationToken.None);
        Assert.Equal(TestTradingRuntime.Now, Assert.Single((await f.Sink.NextResponseAsync()).Data).EventTime);
    }

    [Fact]
    public async Task Derivative_trades_restore_chronology_within_a_millisecond()
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Venue.Reply = _ => """
            [{"contract":"BTC_USDT","id":43,"size":4,"price":"200","create_time_ms":"1699999999.144"},
             {"contract":"BTC_USDT","id":42,"size":3,"price":"199","create_time_ms":"1699999999.144"}]
            """;
        await f.Client.RequestAsync(Commands.RequestTrades(_btc), CancellationToken.None);
        var trades = (await f.Sink.NextResponseAsync()).Data.Cast<TradeTick>();
        Assert.Equal(["42", "43"], trades.Select(t => t.TradeId.Value));
    }

    [Fact]
    public async Task A_start_anchored_trade_limit_counts_forward_from_the_start()
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        int calls = 0;
        f.Venue.Reply = _ =>
        {
            calls++;
            return """
                [{"contract":"BTC_USDT","id":5,"size":1,"price":"200","create_time_ms":"1700000005.000"},
                 {"contract":"BTC_USDT","id":4,"size":1,"price":"200","create_time_ms":"1700000004.000"},
                 {"contract":"BTC_USDT","id":3,"size":1,"price":"200","create_time_ms":"1700000003.000"},
                 {"contract":"BTC_USDT","id":2,"size":1,"price":"200","create_time_ms":"1700000002.000"},
                 {"contract":"BTC_USDT","id":1,"size":1,"price":"200","create_time_ms":"1700000001.000"}]
                """;
        };

        // Anchored at trade 2, a limit of two is trades 2 and 3 - the oldest in the
        // window, as bars, funding and the other adapters count it - not the newest two.
        await f.Client.RequestAsync(Commands.RequestTrades(
            _btc, UnixNanos.FromSeconds(1700000002), UnixNanos.FromSeconds(1700000005), limit: 2), CancellationToken.None);
        var anchored = (await f.Sink.NextResponseAsync()).Data.Cast<TradeTick>();
        Assert.Equal(["2", "3"], anchored.Select(t => t.TradeId.Value));

        // Without a start the same limit is the newest two.
        await f.Client.RequestAsync(Commands.RequestTrades(_btc, null, null, limit: 2), CancellationToken.None);
        var tail = (await f.Sink.NextResponseAsync()).Data.Cast<TradeTick>();
        Assert.Equal(["4", "5"], tail.Select(t => t.TradeId.Value));

        int before = calls;
        await f.Client.RequestAsync(Commands.RequestTrades(_btc, null, null, limit: 0), CancellationToken.None);
        Assert.Empty((await f.Sink.NextResponseAsync()).Data);
        Assert.Equal(before, calls);
    }

    [Fact]
    public async Task Tenths_of_contracts_remain_exact_in_quotes_and_trades()
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        await f.Messages("""
            {"channel":"futures.book_ticker","event":"update","result":{"s":"ETH_USDT","t":1790359189815,
              "b":"2800","a":"2801","B":"4633.4","A":"0.1"}}
            """);
        var quote = Assert.IsType<QuoteTick>(Assert.Single(f.Sink.TakeData()));
        Assert.Equal((46.334m, .001m), (quote.BidSize.Value, quote.AskSize.Value));
        bool negotiated = false;
        f.Venue.Reply = req =>
        {
            negotiated = req.Headers.TryGetValues("X-Gate-Size-Decimal", out var sizes) && sizes.Single() == "1";
            return """[{"contract":"ETH_USDT","id":55,"size":"-0.1","price":"199","create_time_ms":"1699999999.144"}]""";
        };
        await f.Client.RequestAsync(Commands.RequestTrades(GateVenue.ToMarketKey("ETH_USDT")), CancellationToken.None);
        var trade = Assert.IsType<TradeTick>(Assert.Single((await f.Sink.NextResponseAsync()).Data));
        Assert.True(negotiated);
        Assert.Equal(AggressorSide.Seller, trade.Aggressor);
        Assert.Equal(.001m, trade.Size.Value);
    }

    [Fact]
    public async Task Empty_quotes_never_replace_a_valid_derivative_market()
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        await f.Messages("""
            {"channel":"futures.book_ticker","event":"update","result":{"s":"BTC_USDT","t":1790359189814,
             "b":"0","a":"2801","B":"0","A":"1"}}
            """);
        await f.Messages(GatePayloads.FuturesBookTicker);
        Assert.Equal(83746.8m, Assert.IsType<QuoteTick>(Assert.Single(f.Sink.TakeData())).Bid.Value);
    }

    [Theory]
    [InlineData(GateProductType.Spot)]
    [InlineData(GateProductType.Futures)]
    public async Task Closed_candles_cannot_be_revised_or_emitted_again(GateProductType product)
    {
        using Fixture f = new(product);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        await f.Client.SubscribeAsync(Commands.Bars(_series), CancellationToken.None);
        const long start = 1790349960;
        foreach (var (time, closed) in new[] { (start, false), (start, true), (start, true), (start - 60, false), (start + 60, false) })
        {
            await f.Messages(product == GateProductType.Spot
                ? GatePayloads.SpotCandle(time, "100", "110", "95", "105", "4", closed)
                : GatePayloads.FuturesCandle(time, "100", "110", "95", "105", 4, closed));
        }
        var bars = f.Sink.TakeData().Cast<Bar>().ToList();
        Assert.Equal([true, false, true], bars.Select(b => b.IsRevision));
        Assert.Equal(UnixNanos.FromSeconds(start + 120), bars[^1].EventTime);
    }

    [Theory]
    [InlineData(GateProductType.Spot, 6, 40013700725UL)]
    [InlineData(GateProductType.Futures, 4, 126203785686UL)]
    public async Task Complete_depth_follows_the_legacy_best_quote(GateProductType product, int levels, ulong sequence)
    {
        using Fixture f = new(product);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        await f.Messages(product == GateProductType.Spot ? GatePayloads.SpotOrderBook : GatePayloads.FuturesOrderBook);
        var data = f.Sink.TakeData();
        var best = Assert.IsType<QuoteTick>(data[0]);
        Assert.Equal(2, data.Count);
        var book = Assert.IsType<OrderBookDeltas>(data[1]);
        Assert.Equal(RecordFlags.Snapshot | RecordFlags.Last, book.Flags);
        Assert.Equal(best.EventTime, book.EventTime);
        Assert.Equal(sequence, book.Sequence);
        Assert.Equal(BookAction.Clear, book.Deltas[0].Action);
        Assert.Equal(levels + 1, book.Deltas.Count);
        Assert.Equal(best.BidSize, book.Deltas[1].Order.Size);
        Assert.Equal(best.AskSize, book.Deltas.First(d => d.Order.Side == OrderSide.Sell).Order.Size);
        Assert.Equal(book.Flags, book.Deltas[^1].Flags);
    }

    [Fact]
    public async Task Delivery_tickers_retain_the_message_envelope_time()
    {
        using Fixture f = new(GateProductType.Delivery);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        await f.Messages(GatePayloads.DeliveryTicker);
        Assert.Equal(2, f.Sink.TakeData().Count(e => e.EventTime == UnixNanos.FromMilliseconds(1790360096905)));
    }
}
