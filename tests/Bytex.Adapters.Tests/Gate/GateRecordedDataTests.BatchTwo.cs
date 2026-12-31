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

public sealed partial class GateRecordedDataTests
{
    public sealed class BatchTwo
    {
        private static string Frame(string channel, object row) => System.Text.Json.JsonSerializer.Serialize(new { channel, @event = "update", result = row });

        private static string Candle(GateProductType product, long t, string high, bool closed) => product == GateProductType.Spot
            ? GatePayloads.SpotCandle(t, "100", high, "95", "105", "4", closed)
            : GatePayloads.FuturesCandle(t, "100", high, "95", "105", 4, closed);

        [Theory]
        [InlineData(GateProductType.Spot)]
        [InlineData(GateProductType.Futures)]
        public async Task Trade_history_skips_other_markets_before_applying_the_limit(GateProductType product)
        {
            using Fixture f = new(product);
            await f.Instruments.LoadAllAsync(default);
            f.Venue.Reply = _ => product == GateProductType.Spot
                ? """
                    [{"currency_pair":"BTC_USDT","id":"2","amount":"0.1","price":"30000","side":"buy","create_time_ms":"1699999999900"},
                     {"currency_pair":"ETH_USDT","id":"1","amount":"1","price":"2000","side":"buy","create_time_ms":"1699999999800"}]
                    """
                : """
                    [{"contract":"BTC_USDT","id":"2","size":2,"price":"30000","create_time_ms":"1699999999.9"},
                     {"contract":"ETH_USDT","id":"1","size":1,"price":"2000","create_time_ms":"1699999999.8"}]
                    """;

            await f.Client.RequestAsync(Commands.RequestTrades(_btc, UnixNanos.FromSeconds(1699999999),
                TestTradingRuntime.Now, 1), default);

            var trade = Assert.IsType<TradeTick>(Assert.Single((await f.Sink.NextResponseAsync()).Data));
            Assert.Equal("2", trade.TradeId.Value);
            Assert.Equal(30000m, trade.Price.Value);
        }

        [Fact]
        public async Task Issue3906_Start_anchored_trade_limit_keeps_the_earliest_rows()
        {
            using Fixture f = new();
            await f.Instruments.LoadAllAsync(default);
            f.Venue.Reply = _ => """
                [{"contract":"BTC_USDT","id":"c","size":2,"price":"30","create_time_ms":"1699999999.9"},
                 {"contract":"BTC_USDT","id":"b","size":2,"price":"20","create_time_ms":"1699999999.8"},
                 {"contract":"BTC_USDT","id":"a","size":2,"price":"10","create_time_ms":"1699999999.7"}]
                """;
            await f.Client.RequestAsync(Commands.RequestTrades(_btc, UnixNanos.FromSeconds(1699999999), TestTradingRuntime.Now, 2), default);
            Assert.Equal(new[] { "a", "b" }, (await f.Sink.NextResponseAsync()).Data.Cast<TradeTick>().Select(t => t.TradeId.Value));
        }

        [Theory]
        [InlineData(GateProductType.Spot)]
        [InlineData(GateProductType.Futures)]
        public async Task Issue4365_An_interrupted_candle_is_discarded_at_socket_shutdown(GateProductType product)
        {
            using Fixture f = new(product);
            await f.Instruments.LoadAllAsync(default);
            await f.Client.SubscribeAsync(Commands.Bars(_series), default);
            await f.Messages(Candle(product, 120, "110", false));
            f.Sink.TakeData();
            await f.Client.DisconnectAsync(default);
            await f.Messages(Candle(product, 240, "111", false));
            await f.Messages(Candle(product, 240, "112", true));
            var closed = Assert.Single(f.Sink.TakeData().Cast<Bar>(), b => !b.IsRevision);
            Assert.Equal(UnixNanos.FromSeconds(300), closed.EventTime);
        }

        [Fact]
        public async Task Issue4856_Unsorted_snapshot_uses_the_best_eligible_bid_and_ask()
        {
            using Fixture f = new(GateProductType.Spot);
            await f.Instruments.LoadAllAsync(default);
            await f.Messages(Frame("spot.order_book", new { s="BTC_USDT", t=1700000000000L, lastUpdateId=9,
                bids = new[] { new[] {"100", "3"}, new[] {"101", "2"} }, asks = new[] { new[] {"105","7"}, new[] {"103","4"} } }));
            var quote = Assert.Single(f.Sink.TakeData().OfType<QuoteTick>());
            Assert.Equal((101m, 2m, 103m, 4m), (quote.Bid.Value, quote.BidSize.Value, quote.Ask.Value, quote.AskSize.Value));
        }

        [Fact]
        public async Task Issue4866_Only_positive_mark_and_index_updates_are_published()
        {
            using Fixture f = new();
            await f.Instruments.LoadAllAsync(default);
            foreach (string value in new[] { "0", "33" })
            {
                await f.Messages(Frame("futures.tickers", new[] { new { contract="BTC_USDT", mark_price=value, index_price=value } }));
            }
            var data = f.Sink.TakeData();
            Assert.Single(data.OfType<MarkPriceUpdate>());
            Assert.Single(data.OfType<IndexPriceUpdate>());
        }

        [Theory]
        [InlineData(GateProductType.Spot)]
        [InlineData(GateProductType.Futures)]
        public async Task Issue4872_Zero_quantity_or_price_does_not_create_a_trade(GateProductType product)
        {
            using Fixture f = new(product);
            await f.Instruments.LoadAllAsync(default);
            foreach (var (id, price, amount) in new[] { ("bad-size", 10, 0), ("bad-price", 0, 3), ("good", 20, 3) })
            {
                var row = new { id, price, amount, size = amount, side = "buy", currency_pair = "BTC_USDT", contract = "BTC_USDT", create_time_ms = 1700000000000L };
                await f.Messages(product == GateProductType.Spot ? Frame("spot.trades", row) : Frame("futures.trades", new[] { row }));
            }
            var tick = Assert.Single(f.Sink.TakeData().OfType<TradeTick>());
            Assert.Equal(("good", 20m), (tick.TradeId.Value, tick.Price.Value));
        }

        [Theory]
        [InlineData(GateProductType.Spot)]
        [InlineData(GateProductType.Futures)]
        public async Task Issue5046_Inverted_range_cannot_replace_the_valid_forming_candle(GateProductType product)
        {
            using Fixture f = new(product);
            await f.Instruments.LoadAllAsync(default);
            await f.Client.SubscribeAsync(Commands.Bars(_series), default);
            await f.Messages(Candle(product, 120, "91", false));
            await f.Messages(Candle(product, 120, "91", true));
            await f.Messages(Candle(product, 120, "110", true));
            var bar = Assert.IsType<Bar>(Assert.Single(f.Sink.TakeData()));
            Assert.False(bar.IsRevision);
            Assert.Equal(110m, bar.High.Value);
        }

        [Fact]
        public async Task Issue5596_Delivery_rollover_uses_confirmed_contract_volume_and_close()
        {
            using Fixture f = new(GateProductType.Delivery);
            await f.Instruments.LoadAllAsync(default);
            var contract = f.Instruments.GetAll().First(i => i.RawSymbol.Value == "BTC_USDT_20261009");
            var series = new CandleSeries(contract.Id, _series.Spec, CandleOrigin.Provider);
            await f.Client.SubscribeAsync(Commands.Bars(series), default);
            const long t = 1790360040;
            f.Venue.Reply = _ => $$"""[{"t":{{t}},"o":"100","h":"114","l":"95","c":"113","v":90}]""";
            await f.Messages(GatePayloads.DeliveryCandle(t, "100", "110", "95", "105", 31));
            await f.Messages(GatePayloads.DeliveryCandle(t+60, "105", "108", "105", "105", 0));
            var bar = Assert.Single(f.Sink.TakeData().Cast<Bar>(), x => !x.IsRevision);
            Assert.Equal((113m, .009m), (bar.Close.Value, bar.Volume.Value));
        }
    }
}
