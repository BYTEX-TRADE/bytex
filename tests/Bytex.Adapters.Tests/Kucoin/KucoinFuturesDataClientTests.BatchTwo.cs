using System.Text.Json;
using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Kucoin;

public sealed partial class KucoinFuturesDataClientTests
{
    public sealed class BatchTwo
    {
        [Fact]
        public async Task Issue4850_Quote_requires_four_positive_legs()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            foreach (var (bid, ask, sz, other) in new[] { (0, 110, 3, 5), (109, 0, 3, 5), (109, 110, 0, 5), (109, 110, 3, 0), (109, 110, 3, 5) })
            {
                OfflineVenue.Delegate<Action<JsonElement>>(rig.Client, "HandleTicker")(JsonSerializer.SerializeToElement(
                    new { symbol = "XBTUSDTM", bestBidPrice = bid, bestAskPrice = ask, bestBidSize = sz, bestAskSize = other, ts = 100 }));
            }

            var quote = Assert.Single(rig.Sink.TakeData().OfType<QuoteTick>());
            Assert.Equal((109m, 110m, 0.003m, 0.005m), (quote.Bid.Value, quote.Ask.Value, quote.BidSize.Value, quote.AskSize.Value));
        }

        [Fact]
        public async Task Issue4862_Only_valid_resting_depth_reaches_the_book()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            OfflineVenue.Delegate<Action<string, JsonElement>>(rig.Client, "HandleDepth")("XBTUSDTM",
                JsonSerializer.Deserialize<JsonElement>("""{"bids":[[103,2],[102,0]],"asks":[[0,6],[110,7]]}"""));
            var data = rig.Sink.TakeData();
            var book = Assert.Single(data.OfType<OrderBookDeltas>());
            var adds = book.Deltas.Where(x => x.Action == BookAction.Add);
            Assert.Equal([103m, 110m], adds.Select(x => x.Order.Price.Value));
            Assert.Empty(data.OfType<QuoteTick>());
        }

        [Fact]
        public async Task Issue4870_Only_real_trades_are_delivered_with_the_original_identity()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var match = OfflineVenue.Delegate<Action<JsonElement>>(rig.Client, "HandleMatch");
            foreach (var (price, size, tradeId) in new[] { (0, 4, "a"), (80, 0, "b"), (80, 4, "c") })
            {
                match(JsonSerializer.SerializeToElement(new { symbol = "XBTUSDTM", side = "buy", tradeId, price, size, time = 10, ts = 10 }));
            }

            var trade = Assert.Single(rig.Sink.TakeData().OfType<TradeTick>());
            Assert.Equal(("c", 80m, .004m), (trade.TradeId.Value, trade.Price.Value, trade.Size.Value));
        }

        [Fact]
        public async Task Issue4364_Disconnected_candle_is_discarded_before_next_rollover()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            await rig.Client.SubscribeAsync(Commands.Bars(_candleSeries), default);
            var update = OfflineVenue.Delegate<Action<string, JsonElement>>(rig.Client, "HandleCandle");
            void Candle(long time, int price) => update("/contractMarket/limitCandle:XBTUSDTM_1min",
                JsonSerializer.SerializeToElement(new { candles = new long[] { time, price, price, price, price, 2, 2 } }));

            Candle(1699999980, 71);
            await rig.Client.DisconnectAsync(default);
            await rig.ConnectAsync();
            Candle(1700000040, 73);
            Candle(1700000100, 77);
            Bar closed = Assert.Single(rig.Sink.TakeData().OfType<Bar>());
            Assert.Equal((73m, UnixNanos.FromSeconds(1700000100)), (closed.Close.Value, closed.EventTime));
        }

        [Fact]
        public async Task Futures_trade_limits_break_timestamp_ties_by_exchange_sequence()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var trades = new[] { 101, 100, 99 }.Select(sequence => new
            {
                symbol = "XBTUSDTM", ts = 1729177117877000000L, sequence,
                tradeId = sequence.ToString(System.Globalization.CultureInfo.InvariantCulture),
                price = 84000 + sequence, size = 3, side = "buy",
            });
            rig.Server.Handler = new Routes().On("GET", "/api/v1/trade/history",
                KucoinPayloads.Envelope(JsonSerializer.Serialize(trades))).Handle;
            var time = new UnixNanos(1729177117877000000L);

            await rig.Client.RequestAsync(Commands.RequestTrades(_btc, time, time, 1), default);
            var first = Assert.IsType<TradeTick>(Assert.Single((await rig.Sink.NextResponseAsync()).Data));
            await rig.Client.RequestAsync(Commands.RequestTrades(_btc, null, time, 1), default);
            var last = Assert.IsType<TradeTick>(Assert.Single((await rig.Sink.NextResponseAsync()).Data));

            Assert.Equal(("99", "101"), (first.TradeId.Value, last.TradeId.Value));
        }

        [Fact]
        public async Task Issue5514_Trade_limit_follows_anchor_and_inclusive_nanosecond_bounds()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var trades = Enumerable.Range(1, 6).Reverse().Select(i => new
            {
                time = i, ts = i, sequence = $"T{i}", tradeId = $"T{i}", price = 3 + i, size = 5, side = "buy", symbol = "XBTUSDTM",
            });
            rig.Server.Handler = new Routes().On("GET", "/api/v1/trade/history",
                KucoinPayloads.Envelope(JsonSerializer.Serialize(trades))).Handle;
            await rig.Client.RequestAsync(Commands.RequestTrades(_btc, new(2), new(5), 2), default);
            Assert.Equal(["T2", "T3"], (await rig.Sink.NextResponseAsync()).Data.Cast<TradeTick>().Select(x => x.TradeId.Value));
            await rig.Client.RequestAsync(Commands.RequestTrades(_btc, null, new(5), 2), default);
            Assert.Equal(["T4", "T5"], (await rig.Sink.NextResponseAsync()).Data.Cast<TradeTick>().Select(x => x.TradeId.Value));
        }

        [Fact]
        public async Task Issue4583_Funding_cutoff_is_inclusive_only_from_the_first_eligible_millisecond()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            rig.Server.Handler = new Routes().On("GET", "/api/v1/contract/funding-rates", KucoinPayloads.Envelope(
                """[{"timepoint":3000,"fundingRate":0.1},{"timepoint":2000,"fundingRate":0.2}]""")).Handle;
            using KucoinHttp http = new(new KucoinDataClientConfig { ProductType = KucoinProductType.Futures, BaseUrlHttp = rig.Server.HttpBase });
            var at = DateTimeOffset.FromUnixTimeMilliseconds(2000);
            var after = await KucoinHistory.FetchFundingRatesAsync(http, _btc, at.AddTicks(1000), at.AddSeconds(1));
            Assert.Equal(0.1m, Assert.Single(after).Rate);
            var inclusive = await KucoinHistory.FetchFundingRatesAsync(http, _btc, at, at.AddSeconds(1));
            Assert.Equal([0.2m, 0.1m], inclusive.Select(x => x.Rate));
        }

        [Fact]
        public async Task Issue4639_Futures_volume_uses_the_matching_contract()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            rig.Server.Handler = new Routes().On("GET", "/api/v1/kline/query", KucoinPayloads.Envelope(
                """[[1699999920000,100,101,98,99,15,2300]]""")).Handle;
            using KucoinHttp http = new(new KucoinDataClientConfig { ProductType = KucoinProductType.Futures, BaseUrlHttp = rig.Server.HttpBase });
            var btc = rig.Client.Instruments.Find(_btc)!;
            var wrong = CandleSeries.Parse("bx-candle:v2/KUCOIN/ETHUSDT-PERP/minute/1/last/provider");
            await Assert.ThrowsAsync<ArgumentException>(() => KucoinHistory.FetchBarsAsync(http, btc, wrong, null, null, 1, TestTradingRuntime.Now));
            var bars = await KucoinHistory.FetchBarsAsync(http, btc, _candleSeries, null, null, 1, TestTradingRuntime.Now);
            Assert.Equal(.015m, Assert.Single(bars).Volume.Value);
        }

        [Fact]
        public async Task Issue3608_Seeded_futures_week_ends_on_Monday_UTC()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            DateTimeOffset monday = new(2024, 2, 26, 0, 0, 0, TimeSpan.Zero);
            var series = CandleSeries.Parse("bx-candle:v2/KUCOIN/XBTUSDT-PERP/week/1/last/provider");
            rig.TradingRuntime.Clock.SetTime(UnixNanos.FromDateTimeOffset(monday.AddDays(4)));
            rig.Server.Handler = new Routes().On("GET", "/api/v1/kline/query", KucoinPayloads.Envelope(
                $$"""[[{{monday.AddDays(-7).ToUnixTimeMilliseconds()}},100,101,98,99,15,2300]]""")).Handle;
            await rig.Client.SubscribeAsync(Commands.Bars(series), default);
            await OfflineVenue.Delegate<Func<CandleSeries, CancellationToken, Task>>(rig.Client, "SeedAsync")(series, default);
            OfflineVenue.Delegate<Action<string, JsonElement>>(rig.Client, "HandleCandle")("/contractMarket/limitCandle:XBTUSDTM_1week",
                JsonSerializer.SerializeToElement(new { candles = new long[] { monday.AddDays(7).ToUnixTimeSeconds(), 99, 100, 100, 99, 900, 3 } }));
            var bar = Assert.Single(rig.Sink.TakeData().OfType<Bar>());
            Assert.Equal(UnixNanos.FromDateTimeOffset(monday.AddDays(7)), bar.EventTime);
        }

        [Fact]
        public async Task Issue4884_Missing_empty_and_zero_references_do_not_become_marks_or_indices()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var update = OfflineVenue.Delegate<Action<string, string, JsonElement>>(rig.Client, "HandleInstrumentTopic");
            foreach (var row in new[] { "{}", """{"markPrice":"","indexPrice":0}""", """{"markPrice":0}""", """{"markPrice":125,"indexPrice":130}""" })
            {
                update("XBTUSDTM", "mark.index.price", JsonSerializer.Deserialize<JsonElement>(row));
            }

            var data = rig.Sink.TakeData();
            Assert.Equal(125m, Assert.Single(data.OfType<MarkPriceUpdate>()).Value.Value);
            Assert.Equal(130m, Assert.Single(data.OfType<IndexPriceUpdate>()).Value.Value);
        }
    }
}
