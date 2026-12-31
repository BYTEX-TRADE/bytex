using System.Text.Json;
using Bytex.Adapters.Bitget;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Bitget;

// Why: the stream is where this venue's spellings stop agreeing with themselves. One bar length has three names on
// one venue - 1h on spot REST, 1H on derivative REST, candle1H on the socket for both - and the socket is the only
// place a wrong name is reported at all: it answers code 30016 "Param error" and stays open, so a client that reused
// a REST spelling would subscribe to nothing and look connected. Measured by subscribing: candle1h and candle1min are
// both refused on the spot stream and candle1H is served there.
//
// The second thing measured here is how a bar is closed. The venue publishes the candle being built and never says
// one has finished, and it does not reliably push at the interval boundary either: on the quietest contract the venue
// lists, over two hundred seconds, it pushed a fresh candle at one of the three minute boundaries and nothing at the
// other two. So a bar is closed when the next one opens AND by the clock, and both are asserted below.
//
// Every payload in this file is what ws.bitget.com really sent on 2026-09-25.
public sealed partial class BitgetDataClientTests
{
    private static readonly MarketKey _spot = MarketKey.Parse("bx-market:v2/BITGET/BTCUSDT");
    private static readonly MarketKey _perp = MarketKey.Parse("bx-market:v2/BITGET/BTCUSDT-PERP");
    private static readonly CandleSeries _spotBars = CandleSeries.Parse("bx-candle:v2/BITGET/BTCUSDT/minute/1/last/provider");

    private sealed class Rig : IAsyncDisposable
    {
        private WsSession? _session;

        public Rig(BitgetProductType type = BitgetProductType.Spot, bool handleRevisedBars = false, RecordingLogs? logs = null, string? trades = null)
        {
            Routes routes = new Routes()
                .On("GET", BitgetInstrumentProvider.SpotSymbolsPath, BitgetPayloads.SpotSymbols)
                .On("GET", BitgetInstrumentProvider.ContractsPath, BitgetPayloads.UsdtContracts)
                .On("GET", BitgetInstrumentProvider.PositionTiersPath, r => StubResponse.Json(r.Query("symbol") == "BTCUSDT"
                    ? BitgetPayloads.BtcUsdtPositionTiers
                    : BitgetPayloads.Error("40034", "Parameter does not exist")))
                .On("GET", BitgetHistory.SpotHistoryCandlesPath, BitgetPayloads.SpotHistoryCandles)
                .On("GET", BitgetHistory.FuturesHistoryCandlesPath, BitgetPayloads.FuturesHistoryCandles)
                .On("GET", BitgetHistory.FundingHistoryPath, BitgetPayloads.FundingHistory)
                .On("GET", "/api/v2/spot/market/fills", BitgetPayloads.Envelope(trades ?? """
                    [{"symbol":"BTCUSDT","tradeId":"1487442472944254976","side":"buy","price":"83964.93","size":"0.003154","ts":"1790359841571"},
                     {"symbol":"BTCUSDT","tradeId":"1487442469337153536","side":"sell","price":"83953.87","size":"0.002382","ts":"1790359840711"}]
                    """));

            if (trades != null)
            {
                string path = type == BitgetProductType.Spot ? "/api/v2/spot/market/fills" : "/api/v2/mix/market/fills";
                routes.On("GET", path, req => StubResponse.Json(BitgetPayloads.Envelope(JsonSerializer.Serialize(
                    JsonSerializer.Deserialize<JsonElement[]>(trades)!.Take(int.Parse(req.Query("limit")!, System.Globalization.CultureInfo.InvariantCulture))))));
            }

            Server = new LoopbackServer(routes.Handle);
            TradingRuntime = new TestTradingRuntime(logs);
            Client = new BitgetDataClient(new ClientId("BITGET"), new BitgetDataClientConfig
            {
                ProductType = type,
                BaseUrlHttp = Server.HttpBase,
                BaseUrlWs = Server.WsBase,
                HandleRevisedBars = handleRevisedBars,
                InstrumentProvider = new InstrumentProviderConfig { LoadAll = true },
            }, TradingRuntime.Services);

            Client.AttachSink(Sink);
        }

        public LoopbackServer Server { get; }

        public TestTradingRuntime TradingRuntime { get; }

        public BitgetDataClient Client { get; }

        public RecordingDataSink Sink { get; } = new();

        public WsSession Session => _session ?? throw new InvalidOperationException("not connected");

        public async Task<Rig> ConnectAsync()
        {
            await Client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
            _session = await Server.NextSessionAsync();
            return this;
        }

        /// <summary>The next control message the client sent, as "op instType/channel/instId,...".</summary>
        public async Task<string> NextControlMessageAsync(WsSession? session = null)
        {
            using JsonDocument doc = JsonDocument.Parse(await (session ?? Session).ReceiveTextAsync());
            IEnumerable<string> args = doc.RootElement.GetProperty("args").EnumerateArray().Select(a =>
                a.GetProperty("instType").GetString() + "/" + a.GetProperty("channel").GetString() + "/" + a.GetProperty("instId").GetString());

            return doc.RootElement.GetProperty("op").GetString() + " " + string.Join(",", args.Order(StringComparer.Ordinal));
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            TradingRuntime.Dispose();
            await Server.DisposeAsync();
        }
    }

    [Fact]
    public async Task Ticker_lasts_until_both_mark_and_quote_are_released()
    {
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Quotes(_perp), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Mark(_perp), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Mark(_perp), CancellationToken.None);
        Assert.Equal("subscribe USDT-FUTURES/ticker/BTCUSDT", await rig.NextControlMessageAsync());
        await rig.Client.UnsubscribeAsync(new UnsubscribeQuoteTicks(_perp, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Trades(_perp), CancellationToken.None);
        Assert.Equal("subscribe USDT-FUTURES/trade/BTCUSDT", await rig.NextControlMessageAsync());
        await rig.Client.UnsubscribeAsync(new UnsubscribeMarkPrices(_perp, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        Assert.Equal("unsubscribe USDT-FUTURES/ticker/BTCUSDT", await rig.NextControlMessageAsync());
    }

    private const string Trades = """
        [{"tradeId":"102","price":"56","size":"2","ts":"1790359841571","side":"buy"},
         {"tradeId":"101","price":"55","size":"2","ts":"1790359841571","side":"buy"},
         {"tradeId":"100","price":"54","size":"1","ts":"1790359841500","side":"sell"}]
        """;

    [Fact]
    public async Task Rest_trades_reverse_timestamp_ties()
    {
        await using Rig rig = await new Rig(trades: Trades).ConnectAsync();
        await rig.Client.RequestAsync(Commands.RequestTrades(_spot), CancellationToken.None);
        DataResponse response = await rig.Sink.NextResponseAsync();
        Assert.Equal(["100", "101", "102"], response.Data.Cast<TradeTick>().Select(t => t.TradeId.Value));
    }

    [Fact]
    public async Task Socket_trades_reverse_timestamp_ties()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Trades(_spot), CancellationToken.None);
        await rig.NextControlMessageAsync();
        await rig.Session.SendTextAsync("""
            {"action":"update","arg":{"instType":"SPOT","channel":"trade","instId":"BTCUSDT"},"data":
            """ + Trades + "}");
        foreach (string id in new[] { "100", "101", "102" })
        {
            Assert.Equal(id, Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync()).TradeId.Value);
        }
    }

    [Fact]
    public async Task A_newer_snapshot_finalizes_the_candle_in_progress_once()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Bars(_spotBars), CancellationToken.None);
        await rig.NextControlMessageAsync();
        await rig.Session.SendTextAsync(BitgetPayloads.CandleUpdate("1790358720000", "83720", "2"));
        await rig.Session.SendTextAsync(BitgetPayloads.CandleSnapshot);
        await rig.Session.SendTextAsync(BitgetPayloads.CandleSnapshot);
        await rig.Session.SendTextAsync(BitgetPayloads.CandleUpdate("1790358840000", "83730", "1"));
        Bar first = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());
        Assert.Equal(UnixNanos.FromMilliseconds(1_790_358_780_000), first.EventTime);
        Assert.Equal(83715.7m, first.Close.Value);
        Assert.Equal(0.100386m, first.Volume.Value);
        Assert.Equal(UnixNanos.FromMilliseconds(1_790_358_840_000), Assert.IsType<Bar>(await rig.Sink.NextDataAsync()).EventTime);
    }

    // ----- subscriptions -----

    [Fact]
    public async Task A_subscription_names_the_market_the_channel_and_the_instrument()
    {
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.Client.SubscribeAsync(Commands.Quotes(_spot), CancellationToken.None);

        Assert.Equal("subscribe SPOT/ticker/BTCUSDT", await rig.NextControlMessageAsync());
    }

    [Fact]
    public async Task A_derivative_subscription_names_the_product_type_as_the_instrument_type()
    {
        // The only thing that tells this venue's families apart: the address is the same and so is the channel name.
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();

        await rig.Client.SubscribeAsync(Commands.Trades(_perp), CancellationToken.None);

        Assert.Equal("subscribe USDT-FUTURES/trade/BTCUSDT", await rig.NextControlMessageAsync());
    }

    [Fact]
    public async Task A_candle_subscription_uses_the_spelling_only_the_socket_accepts()
    {
        // candle1min and candle1h are refused with code 30016 and candle1m and candle1H are served, on both markets.
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.Client.SubscribeAsync(Commands.Bars(_spotBars), CancellationToken.None);
        Assert.Equal("subscribe SPOT/candle1m/BTCUSDT", await rig.NextControlMessageAsync());

        await rig.Client.SubscribeAsync(Commands.Bars(CandleSeries.Parse("bx-candle:v2/BITGET/BTCUSDT/hour/1/last/provider")), CancellationToken.None);
        Assert.Equal("subscribe SPOT/candle1H/BTCUSDT", await rig.NextControlMessageAsync());
    }

    [Theory]
    [InlineData(0, "books")]
    [InlineData(5, "books5")]
    [InlineData(15, "books15")]
    [InlineData(50, "books")]
    public async Task A_book_subscription_is_served_by_a_channel_at_least_as_deep_as_it_asked_for(int depth, string channel)
    {
        // The venue publishes two fixed depths as repeated snapshots and the whole book as deltas. A depth it does not
        // publish is served by the whole book rather than by a nearer snapshot: fifty levels answered with fifteen
        // would be quietly short.
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.Client.SubscribeAsync(Commands.Book(_spot, depth), CancellationToken.None);

        Assert.Equal($"subscribe SPOT/{channel}/BTCUSDT", await rig.NextControlMessageAsync());
    }

    [Fact]
    public async Task The_same_subscription_twice_is_sent_once()
    {
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.Client.SubscribeAsync(Commands.Quotes(_spot), CancellationToken.None);
        Assert.Equal("subscribe SPOT/ticker/BTCUSDT", await rig.NextControlMessageAsync());

        await rig.Client.SubscribeAsync(Commands.Quotes(_spot), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Trades(_spot), CancellationToken.None);

        // The trade subscription is the next thing on the wire, so nothing was sent for the repeat.
        Assert.Equal("subscribe SPOT/trade/BTCUSDT", await rig.NextControlMessageAsync());
    }

    [Fact]
    public async Task Unsubscribing_a_book_stops_every_book_channel_of_that_instrument()
    {
        // The command names no depth, so which of the three channels was subscribed is not in it. Anything less than
        // all of them would leave one running.
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.Client.SubscribeAsync(Commands.Book(_spot, 5), CancellationToken.None);
        await rig.NextControlMessageAsync();
        await rig.Client.SubscribeAsync(Commands.Book(_spot, 15), CancellationToken.None);
        await rig.NextControlMessageAsync();

        await rig.Client.UnsubscribeAsync(new UnsubscribeOrderBookDeltas(_spot, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);

        Assert.Equal("unsubscribe SPOT/books15/BTCUSDT,SPOT/books5/BTCUSDT", await rig.NextControlMessageAsync());
    }

    [Fact]
    public async Task Everything_is_subscribed_again_after_the_socket_comes_back()
    {
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.Client.SubscribeAsync(Commands.Quotes(_spot), CancellationToken.None);
        Assert.Equal("subscribe SPOT/ticker/BTCUSDT", await rig.NextControlMessageAsync());

        rig.Session.Drop();
        WsSession second = await rig.Server.NextSessionAsync();

        Assert.Equal("subscribe SPOT/ticker/BTCUSDT", await rig.NextControlMessageAsync(second));
    }

    [Fact]
    public async Task A_subscription_this_client_cannot_serve_is_reported_rather_than_dropped()
    {
        // Spot has no mark price, no index price and no funding, so a subscription for one of them has to be refused
        // where it is asked rather than accepted and never answered.
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.Client.SubscribeAsync(Commands.Mark(_spot), CancellationToken.None);

        Assert.Contains("SubscribeMarkPrices", Assert.Single(rig.Sink.SubscriptionFailures).Reason, StringComparison.Ordinal);
    }

    // ----- what the venue really sent -----

    [Fact]
    public async Task A_spot_ticker_becomes_a_quote()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Quotes(_spot), CancellationToken.None);
        await rig.NextControlMessageAsync();

        await rig.Session.SendTextAsync(BitgetPayloads.SpotTicker);
        QuoteTick quote = Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());

        Assert.Equal(_spot, quote.MarketKey);
        Assert.Equal(83715.69m, quote.Bid.Value);
        Assert.Equal(83715.7m, quote.Ask.Value);
        Assert.Equal(0.074435m, quote.BidSize.Value);
        Assert.Equal(2.145777m, quote.AskSize.Value);
        Assert.Equal(UnixNanos.FromMilliseconds(1_790_358_774_065), quote.EventTime);
    }

    [Fact]
    public async Task A_derivative_ticker_carries_four_kinds_of_data_on_one_channel()
    {
        // The quote, the mark price, the index price and the funding rate with the time of the next settlement all
        // arrive in one row, which is why three different subscriptions ask for the same channel.
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Mark(_perp), CancellationToken.None);
        await rig.NextControlMessageAsync();

        await rig.Session.SendTextAsync(BitgetPayloads.FuturesTicker);

        List<IData> published = [];
        for (int i = 0; i < 4; i++)
        {
            published.Add(await rig.Sink.NextDataAsync());
        }

        Assert.Single(published.OfType<QuoteTick>());
        Assert.Equal(83692.3m, Assert.Single(published.OfType<MarkPriceUpdate>()).Value.Value);
        // Rounded to the contract's own tick, which is a tenth: a price crossing into the engine is the
        // instrument's price and not a free-form number.
        Assert.Equal(83720.9m, Assert.Single(published.OfType<IndexPriceUpdate>()).Value.Value);

        FundingRateUpdate funding = Assert.Single(published.OfType<FundingRateUpdate>());
        Assert.Equal(0.0001m, funding.Rate);
        Assert.Equal(UnixNanos.FromMilliseconds(1_790_380_800_000), funding.NextFundingTime);
    }

    [Fact]
    public async Task A_trade_becomes_a_trade_tick_with_the_takers_side()
    {
        // The rows carry no symbol of their own - it is in the subscription argument - so a reader that looked for
        // one on the row would publish nothing.
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Trades(_spot), CancellationToken.None);
        await rig.NextControlMessageAsync();

        await rig.Session.SendTextAsync(BitgetPayloads.SpotTrade);
        TradeTick trade = Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync());

        Assert.Equal(_spot, trade.MarketKey);
        Assert.Equal(83715.7m, trade.Price.Value);
        Assert.Equal(0.000012m, trade.Size.Value);
        Assert.Equal(AggressorSide.Buyer, trade.Aggressor);
        Assert.Equal("1487438024184414208", trade.TradeId.Value);
    }

    [Fact]
    public async Task Issue3010_DepthLimitedChannelIdentifiesPartialSnapshots()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Book(_spot, 5), CancellationToken.None);
        await rig.NextControlMessageAsync();
        await rig.Session.SendTextAsync(BitgetPayloads.SpotBooks5);
        var snapshot = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        Assert.True(snapshot.Flags.HasFlag(RecordFlags.TopOfBook));
    }

    [Fact]
    public async Task A_depth_limited_book_arrives_as_a_snapshot_every_time()
    {
        // books5 and books15 never send a delta: each message is the whole of that depth again, so each one clears
        // what came before it.
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Book(_spot, 5), CancellationToken.None);
        await rig.NextControlMessageAsync();

        await rig.Session.SendTextAsync(BitgetPayloads.SpotBooks5);
        OrderBookDeltas book = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());

        Assert.True(book.Flags.HasFlag(RecordFlags.Snapshot));
        Assert.Equal(BookAction.Clear, book.Deltas[0].Action);
        Assert.Equal(5, book.Deltas.Count);
        Assert.All(book.Deltas.Skip(1), d => Assert.Equal(BookAction.Add, d.Action));

        // And the top of it as a quote, which is the only way to get one at a depth here: the ticker channel carries
        // one level.
        QuoteTick quote = Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
        Assert.Equal(83715.69m, quote.Bid.Value);
        Assert.Equal(83715.7m, quote.Ask.Value);
    }

    [Fact]
    public async Task The_whole_book_channel_removes_a_level_with_a_size_of_zero()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Book(_spot, 0), CancellationToken.None);
        await rig.NextControlMessageAsync();

        // The snapshot first, because a delta on its own describes changes to a book nothing has.
        await rig.Session.SendTextAsync(BitgetPayloads.SpotBooks5.Replace("books5", "books", StringComparison.Ordinal));
        await rig.Sink.NextDataAsync();
        await rig.Sink.NextDataAsync();

        await rig.Session.SendTextAsync(BitgetPayloads.SpotBooksDelta);
        OrderBookDeltas deltas = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());

        Assert.False(deltas.Flags.HasFlag(RecordFlags.Snapshot));
        Assert.Equal(BookAction.Delete, deltas.Deltas[0].Action);
        Assert.Equal(BookAction.Update, deltas.Deltas[1].Action);
    }

    [Fact]
    public async Task A_pong_is_not_read_as_a_message()
    {
        // The venue's heartbeat is four characters of plain text. A client that parsed it as JSON would log a warning
        // every twenty seconds for the life of the node.
        RecordingLogs logs = new();
        await using Rig rig = await new Rig(logs: logs).ConnectAsync();

        await rig.Session.SendTextAsync("pong");
        await rig.Session.SendTextAsync(BitgetPayloads.SpotTicker);
        await rig.Client.SubscribeAsync(Commands.Quotes(_spot), CancellationToken.None);
        await rig.NextControlMessageAsync();
        await rig.Session.SendTextAsync(BitgetPayloads.SpotTicker);
        await rig.Sink.NextDataAsync();

        Assert.DoesNotContain(logs.Warnings, w => w.Contains("unreadable", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_refused_subscription_is_reported_because_nothing_else_would_say_so()
    {
        // The socket stays open and simply sends nothing, so this message is the only place a channel name the venue
        // does not publish is visible at all.
        RecordingLogs logs = new();
        await using Rig rig = await new Rig(logs: logs).ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Quotes(_spot), CancellationToken.None);
        await rig.NextControlMessageAsync();

        await rig.Session.SendTextAsync(BitgetPayloads.SubscribeError);

        // A ticker behind it, and waiting for the quote it becomes. The client reads one message at a time off the
        // socket, so a quote built from the SECOND message proves the first has already been handled - which is what
        // this test needs and is a condition rather than a guess at how long the handler takes.
        await rig.Session.SendTextAsync(BitgetPayloads.SpotTicker);
        Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());

        Assert.Contains(logs.Warnings, w => w.Contains("30016", StringComparison.Ordinal));
    }

    // ----- bars, which the venue never says are finished -----

    [Fact]
    public async Task The_opening_snapshot_publishes_nothing_and_only_seeds_the_candle_being_built()
    {
        // The venue answers a one-minute candle subscription with hours of historical rows. Publishing them would
        // turn a subscription into an unasked-for history request with no window and no limit; history is
        // RequestBars's job, and the last row of the snapshot is the candle being built.
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Bars(_spotBars), CancellationToken.None);
        await rig.NextControlMessageAsync();

        await rig.Session.SendTextAsync(BitgetPayloads.CandleSnapshot);

        // The next bar published is the one the snapshot's last row became, closed by the update that follows it -
        // not one of the rows before it.
        await rig.Session.SendTextAsync(BitgetPayloads.CandleUpdate("1790358840000", "83730.0", "2"));
        Bar bar = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());

        Assert.Equal(UnixNanos.FromMilliseconds(1_790_358_780_000 + 60_000), bar.EventTime);
        Assert.Equal(0m, bar.Volume.Value);
    }

    [Fact]
    public async Task A_bar_is_closed_when_the_next_one_opens_and_carries_its_last_state()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Bars(_spotBars), CancellationToken.None);
        await rig.NextControlMessageAsync();

        await rig.Session.SendTextAsync(BitgetPayloads.CandleUpdate("1790358780000", "83720.0", "1"));
        await rig.Session.SendTextAsync(BitgetPayloads.CandleUpdate("1790358780000", "83725.0", "3"));
        await rig.Session.SendTextAsync(BitgetPayloads.CandleUpdate("1790358840000", "83730.0", "1"));

        Bar bar = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());

        // Close-stamped, and the LAST state of that minute rather than the first.
        Assert.Equal(UnixNanos.FromMilliseconds(1_790_358_840_000), bar.EventTime);
        Assert.Equal(83725.0m, bar.Close.Value);
        Assert.Equal(3m, bar.Volume.Value);
        Assert.False(bar.IsRevision);
    }

    [Fact]
    public async Task A_bar_is_closed_by_the_clock_when_the_venue_goes_quiet()
    {
        // Measured on the quietest contract the venue lists: over two hundred seconds it pushed a fresh candle at one
        // of the three minute boundaries and nothing at the other two. Waiting for the next candle would publish a
        // bar minutes late, or never, and a strategy on bars would simply stop being called.
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Bars(_spotBars), CancellationToken.None);
        await rig.NextControlMessageAsync();

        await rig.Session.SendTextAsync(BitgetPayloads.CandleUpdate("1790358780000", "83720.0", "1"));

        // Past the end of that minute and past the grace the client allows for a late update.
        rig.TradingRuntime.Clock.SetTime(UnixNanos.FromMilliseconds(1_790_358_780_000 + 60_000 + 5_000));

        Bar bar = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());
        Assert.Equal(UnixNanos.FromMilliseconds(1_790_358_840_000), bar.EventTime);
        Assert.Equal(83720.0m, bar.Close.Value);
    }

    [Fact]
    public async Task The_candle_being_built_is_published_as_a_revision_only_when_that_is_asked_for()
    {
        await using Rig rig = await new Rig(handleRevisedBars: true).ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Bars(_spotBars), CancellationToken.None);
        await rig.NextControlMessageAsync();

        await rig.Session.SendTextAsync(BitgetPayloads.CandleUpdate("1790358780000", "83720.0", "1"));
        Bar revision = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());

        Assert.True(revision.IsRevision);
        Assert.Equal(83720.0m, revision.Close.Value);
    }

    [Fact]
    public async Task A_candle_older_than_the_one_being_built_is_ignored()
    {
        // The venue repeats rows when a subscription is made again, and a row older than the one in hand must not
        // close it: that would publish a bar covering the wrong minute.
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Bars(_spotBars), CancellationToken.None);
        await rig.NextControlMessageAsync();

        await rig.Session.SendTextAsync(BitgetPayloads.CandleUpdate("1790358840000", "83730.0", "1"));
        await rig.Session.SendTextAsync(BitgetPayloads.CandleUpdate("1790358780000", "83720.0", "1"));
        await rig.Session.SendTextAsync(BitgetPayloads.CandleUpdate("1790358900000", "83740.0", "1"));

        Bar bar = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());
        Assert.Equal(UnixNanos.FromMilliseconds(1_790_358_900_000), bar.EventTime);
        Assert.Equal(83730.0m, bar.Close.Value);
    }

    // ----- requests -----

    [Fact]
    public async Task Bars_are_requested_through_the_shared_history_helper()
    {
        // Which matters because a catalog download calls the same method: stored bars and a node's bars come from one
        // piece of code rather than two that agree until the venue changes a default.
        await using Rig rig = await new Rig().ConnectAsync();

        // The recorded candles are from the day they were recorded, and a bar that has not closed by "now" is not a
        // bar. The test clock is moved to just after the last of them so that all five have.
        rig.TradingRuntime.Clock.SetTime(UnixNanos.FromMilliseconds(1_790_358_960_000));

        await rig.Client.RequestAsync(
            Commands.RequestBars(_spotBars, null, null, 5),
            CancellationToken.None).WaitAsync(Wait.Timeout);

        DataResponse response = await rig.Sink.NextResponseAsync();
        Assert.Equal(typeof(Bar), response.DataType);
        Assert.Equal(5, response.Data.Count);

        // The spot spelling, on the endpoint that holds the venue's whole history.
        Assert.Equal("1min", Assert.Single(rig.Server.RequestsTo(BitgetHistory.SpotHistoryCandlesPath)).Query("granularity"));
    }

    [Fact]
    public async Task Funding_is_requested_on_the_perpetual_families_and_refused_on_spot()
    {
        await using Rig futures = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();

        await futures.Client.RequestAsync(
            Commands.RequestFundingRates(_perp, null, null, null),
            CancellationToken.None).WaitAsync(Wait.Timeout);

        DataResponse answered = await futures.Sink.NextResponseAsync();
        Assert.Equal(typeof(FundingRateUpdate), answered.DataType);
        Assert.Equal(5, answered.Data.Count);

        await using Rig spot = await new Rig().ConnectAsync();
        await spot.Client.RequestAsync(
            Commands.RequestFundingRates(_spot, null, null, null),
            CancellationToken.None).WaitAsync(Wait.Timeout);

        DataResponse refused = await spot.Sink.NextResponseAsync();
        Assert.NotNull(refused.Error);
    }

    [Fact]
    public async Task Recent_trades_come_back_oldest_first()
    {
        // The venue answers newest first here as it does for funding, and everything above the adapter reads a series
        // forwards.
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.Client.RequestAsync(Commands.RequestTrades(_spot), CancellationToken.None).WaitAsync(Wait.Timeout);
        DataResponse response = await rig.Sink.NextResponseAsync();

        Assert.Equal(2, response.Data.Count);
        TradeTick[] trades = [.. response.Data.Cast<TradeTick>()];
        Assert.True(trades[0].EventTime < trades[1].EventTime);
        Assert.Equal(AggressorSide.Seller, trades[0].Aggressor);
    }

    [Fact]
    public async Task Blank_ticker_cells_are_absent_but_zero_funding_is_real()
    {
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Mark(_perp), CancellationToken.None);
        await rig.NextControlMessageAsync();
        await rig.Session.SendTextAsync("""
            {"arg":{"instType":"USDT-FUTURES","channel":"ticker","instId":"BTCUSDT"},"action":"snapshot","data":[
            {"instId":"BTCUSDT","ts":"","markPrice":" ","indexPrice":"","fundingRate":""},
            {"instId":"BTCUSDT","ts":" ","fundingRate":"0","nextFundingTime":""}]}
            """);
        FundingRateUpdate update = Assert.IsType<FundingRateUpdate>(await rig.Sink.NextDataAsync());
        Assert.Equal(0m, update.Rate);
        Assert.Null(update.NextFundingTime);
        Assert.Equal(TestTradingRuntime.Now, update.EventTime);
    }

    [Fact]
    public async Task Issue3098_Interrupted_candles_are_discarded_but_the_next_quiet_minute_closes_once()
    {
        await using Rig rig = await new Rig(handleRevisedBars: true).ConnectAsync();
        Assert.Equal("connected", await rig.Sink.NextConnectionEventAsync());
        await rig.Client.SubscribeAsync(Commands.Bars(_spotBars), CancellationToken.None);
        await rig.NextControlMessageAsync();
        await rig.Session.SendTextAsync(BitgetPayloads.CandleUpdate("1790358780000", "83720.0", "1"));
        Assert.True(Assert.IsType<Bar>(await rig.Sink.NextDataAsync()).IsRevision);
        rig.Server.AcceptWebSockets = false;
        rig.Session.Drop();
        Assert.StartsWith("disconnected", await rig.Sink.NextConnectionEventAsync(), StringComparison.Ordinal);
        rig.TradingRuntime.Clock.SetTime(UnixNanos.FromMilliseconds(1_790_358_905_000));
        rig.Server.AcceptWebSockets = true;
        var next = await rig.Server.NextSessionAsync();
        await rig.NextControlMessageAsync(next);
        await next.SendTextAsync(BitgetPayloads.CandleUpdate("1790358960000", "83760.0", "2"));
        Assert.True(Assert.IsType<Bar>(await rig.Sink.NextDataAsync()).IsRevision);
        rig.TradingRuntime.Clock.SetTime(UnixNanos.FromMilliseconds(1_790_359_025_000));
        var closed = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());
        Assert.False(closed.IsRevision);
        Assert.Equal(UnixNanos.FromMilliseconds(1_790_359_020_000), closed.EventTime);
        Assert.Equal(83760.0m, closed.Close.Value);
        Assert.Empty(rig.Sink.TakeData());
    }

    [Fact]
    public async Task Issue3297_Funding_split_after_settlement_charges_it_once()
    {
        await using Rig rig = new(BitgetProductType.UsdtFutures);
        await rig.ConnectAsync();
        UnixNanos at = UnixNanos.FromMilliseconds(1790323200000);
        UnixNanos next = at.Add(TimeSpan.FromHours(8));
        async Task<FundingRateUpdate[]> Rates(UnixNanos from, UnixNanos to)
        {
            await rig.Client.RequestAsync(Commands.RequestFundingRates(_perp, from, to, null), default);
            var result = await rig.Sink.NextResponseAsync();
            Assert.Null(result.Error);
            return result.Data.Cast<FundingRateUpdate>().ToArray();
        }

        var first = Assert.Single(await Rates(at.AddNanos(-1), at));
        Assert.Equal(first.EventTime, Assert.Single(await Rates(at, at)).EventTime);
        var second = Assert.Single(await Rates(at.AddNanos(1), next));
        Assert.Equal(next, second.EventTime);
        Assert.Equal(0.000131m, first.Rate + second.Rate);
    }

    [Theory]
    [InlineData(BitgetProductType.Spot)]
    [InlineData(BitgetProductType.UsdtFutures)]
    public async Task Issue3310_An_out_of_range_trade_cannot_consume_the_requested_limit(BitgetProductType type)
    {
        await using Rig rig = await new Rig(type, trades: Trades).ConnectAsync();
        MarketKey id = type == BitgetProductType.Spot ? _spot : _perp;
        await rig.Client.RequestAsync(Commands.RequestTrades(id, end: UnixNanos.FromMilliseconds(1790359841500), limit: 1), default);
        var result = await rig.Sink.NextResponseAsync();
        Assert.Null(result.Error);
        Assert.Equal("100", Assert.IsType<TradeTick>(Assert.Single(result.Data)).TradeId.Value);
        await rig.Client.RequestAsync(Commands.RequestTrades(id, start: UnixNanos.FromMilliseconds(1790359841571), limit: 1), default);
        var tied = await rig.Sink.NextResponseAsync();
        Assert.Equal("101", Assert.IsType<TradeTick>(Assert.Single(tied.Data)).TradeId.Value);
    }

    [Fact]
    public async Task Issue3052_Quiet_months_on_the_stream_roll_at_calendar_midnight()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var months = _spotBars with { Spec = new SamplingRule(1, SamplingMethod.Month, PriceType.Last) };
        await rig.Client.SubscribeAsync(Commands.Bars(months), default);
        Assert.Contains("candle1Mutc", await rig.NextControlMessageAsync(), StringComparison.Ordinal);
        await rig.Session.SendTextAsync(BitgetPayloads.CandleUpdate("1704067200000", "83720.0", "1")
            .Replace("candle1m", "candle1Mutc", StringComparison.Ordinal));
        var january = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        for (int i = 1; i <= 4; i++)
        {
            var close = UnixNanos.FromDateTimeOffset(january.AddMonths(i));
            rig.TradingRuntime.Clock.SetTime(close.Add(TimeSpan.FromSeconds(5)));
            var bar = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());
            Assert.Equal(close, bar.EventTime);
            Assert.Equal(i == 1 ? 1m : 0m, bar.Volume.Value);
        }
    }
}
