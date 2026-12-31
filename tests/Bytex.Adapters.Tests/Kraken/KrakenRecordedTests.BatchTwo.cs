using System.Text.Json;
using Bytex.Adapters.Kraken;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;
using Bytex.Core.Model.Data;
using Bytex.Core.Adapters;
using Bytex.Live.Network;
namespace Bytex.Adapters.Tests.Kraken;

public sealed partial class KrakenRecordedTests
{
    public sealed partial class BatchTwo
    {
        private static Task LoadFeed(Fixture f) => OfflineVenue.Read<InstrumentProviderBase>(f.Feed, "_instruments").LoadAllAsync(default);
        private static string SpotFrame(string channel, object row, string type = "update") => JsonSerializer.Serialize(new { channel, type, data = new[]{row} });
        private static string Candle(bool futures, int minute, decimal high = 112) => futures
            ? JsonSerializer.Serialize(new { feed = "candles_trade_1m", product_id = "PF_XBTUSD", candle = new { time = minute * 60000L, open=100, high, low=95, close=105, volume=2 } })
            : SpotFrame("ohlc", new { symbol = "BTC/USD", interval = 1, timestamp = $"2024-01-01T00:{minute:D2}:00Z", open=100, high, low=95, close=105, volume=2 });

        private static async Task SubscribeCandles(Fixture f)
        {
            await LoadFeed(f);
            await f.Feed.SubscribeAsync(Commands.Bars(new CandleSeries(f.Key, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last), CandleOrigin.Provider)), default);
        }

        [Fact]
        public async Task Issue4366_Spot_socket_shutdown_discards_its_unconfirmed_candle()
        {
            using Fixture f = new();
            await SubscribeCandles(f);
            await f.Market(Candle(false, 10));
            await f.Feed.DisconnectAsync(default);
            f.Data.TakeData();
            await f.Market(Candle(false, 12));
            await f.Market(Candle(false, 13));
            Assert.Single(f.Data.TakeData().OfType<Bar>(), b => !b.IsRevision);
        }

        [Fact]
        public async Task Issue4537_Futures_socket_shutdown_does_not_close_a_pre_gap_candle()
        {
            using Fixture f = new(true);
            await SubscribeCandles(f);
            await f.Market(Candle(true, 10));
            await f.Feed.DisconnectAsync(default);
            f.Data.TakeData();
            await f.Market(Candle(true, 12));
            await f.Market(Candle(true, 13));
            var closed = Assert.Single(f.Data.TakeData().OfType<Bar>(), b => !b.IsRevision);
            Assert.Equal(UnixNanos.FromSeconds(13*60), closed.EventTime);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Issue4671_Only_a_positive_two_sided_ticker_produces_a_quote(bool futures)
        {
            using Fixture f = new(futures);
            await LoadFeed(f);
            foreach (var (bid,size) in new[] { (0,1),(100,0),(101,3) })
            {
                await f.Market(futures ? JsonSerializer.Serialize(new { feed="ticker", product_id="PF_XBTUSD", bid, ask=103, bid_size=size, ask_size=2})
                    : SpotFrame("ticker", new {symbol="BTC/USD",bid,ask=103,bid_qty=size,ask_qty=2}));
            }
            var tick = Assert.Single(f.Data.TakeData().OfType<QuoteTick>());
            Assert.Equal((101m,3m), (tick.Bid.Value,tick.BidSize.Value));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Issue4846_Invalid_price_never_enters_a_Kraken_depth_snapshot(bool futures)
        {
            using Fixture f = new(futures);
            await LoadFeed(f);
            await f.Feed.SubscribeAsync(Commands.Book(f.Key), default);
            var bids = new[]{new {price=100,qty=3}};
            var asks = new[]{new {price=0,qty=7},new {price=103,qty=2}};
            await f.Market(futures ? JsonSerializer.Serialize(new {feed="book_snapshot",product_id="PF_XBTUSD",seq=3,timestamp=1700000000000L,bids,asks})
                : SpotFrame("book", new {symbol="BTC/USD",bids,asks}, "snapshot"));
            var rows = f.Data.TakeData();
            var quote = Assert.Single(rows.OfType<QuoteTick>());
            Assert.Equal(103m, quote.Ask.Value);
            Assert.DoesNotContain(Assert.Single(rows.OfType<OrderBookDeltas>()).Deltas, d => d.Action == BookAction.Add && d.Order.Price.Value <= 0m);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Issue4868_Invalid_trades_do_not_move_the_last_price(bool futures)
        {
            using Fixture f = new(futures);
            await LoadFeed(f);
            foreach (var (id,price,qty) in new[]{("bad1",0,2),("bad2",30,0),("valid",40,3)})
            {
                await f.Market(futures ? JsonSerializer.Serialize(new { feed="trade",product_id="PF_XBTUSD",uid=id,price,qty,side="buy",time=1700000000000L})
                    : SpotFrame("trade", new {symbol="BTC/USD",trade_id=id,price,qty,side="buy"}));
            }
            var tick=Assert.Single(f.Data.TakeData().OfType<TradeTick>());
            Assert.Equal(("valid",40m,3m),(tick.TradeId.Value,tick.Price.Value,tick.Size.Value));
        }

        [Fact]
        public async Task Issue4882_Mark_and_index_survive_a_zero_ticker_without_emitting_zero_prices()
        {
            using Fixture f = new(true);
            await LoadFeed(f);
            foreach(int price in new[]{0,40}) { await f.Market(JsonSerializer.Serialize(new {feed="ticker",product_id="PF_XBTUSD",markPrice=price,index=price})); }
            var data=f.Data.TakeData();
            Assert.Single(data.OfType<MarkPriceUpdate>());
            Assert.Single(data.OfType<IndexPriceUpdate>());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Issue5044_A_corrupt_same_interval_row_cannot_replace_the_last_valid_range(bool futures)
        {
            using Fixture f = new(futures);
            await SubscribeCandles(f);
            await f.Market(Candle(futures, 10));
            await f.Market(Candle(futures, 10, 90));
            await f.Market(Candle(futures, 11));
            var bar = Assert.Single(f.Data.TakeData().OfType<Bar>(), b => !b.IsRevision);
            Assert.Equal((112m,95m), (bar.High.Value,bar.Low.Value));
        }
    }
}
