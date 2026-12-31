using System.Globalization;
using System.Text.Json;
using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Kucoin;

public sealed partial class KucoinDataClientTests
{
    public sealed class BatchTwo
    {
        [Fact]
        public async Task Issue4850_Quote_requires_four_positive_legs()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            foreach (var (bid, ask, sz, other) in new[] { (0, 110, 3, 5), (109, 0, 3, 5), (109, 110, 0, 5), (109, 110, 3, 0), (109, 110, 3, 5) })
            {
                OfflineVenue.Delegate<Action<string, JsonElement>>(rig.Client, "HandleLevel1")("BTC-USDT",
                    JsonSerializer.SerializeToElement(new { bids = new[] { bid, sz }, asks = new[] { ask, other } }));
            }

            var quote = Assert.Single(rig.Sink.TakeData().OfType<QuoteTick>());
            Assert.Equal((109m, 110m, 3m, 5m), (quote.Bid.Value, quote.Ask.Value, quote.BidSize.Value, quote.AskSize.Value));
        }

        [Fact]
        public async Task Issue4862_Only_valid_resting_depth_reaches_the_book()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            OfflineVenue.Delegate<Action<string, JsonElement>>(rig.Client, "HandleDepth")("BTC-USDT",
                JsonSerializer.Deserialize<JsonElement>("""{"bids":[[103,2],[102,0]]}"""));
            var data = rig.Sink.TakeData();
            var book = Assert.Single(data.OfType<OrderBookDeltas>());
            var adds = book.Deltas.Where(x => x.Action == BookAction.Add);
            Assert.Equal([103m], adds.Select(x => x.Order.Price.Value));
            Assert.Empty(data.OfType<QuoteTick>());
        }

        [Fact]
        public async Task Issue4870_Only_real_trades_are_delivered_with_the_original_identity()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var match = OfflineVenue.Delegate<Action<JsonElement>>(rig.Client, "HandleMatch");
            foreach (var (price, size, tradeId) in new[] { (0, 4, "a"), (80, 0, "b"), (80, 4, "c") })
            {
                match(JsonSerializer.SerializeToElement(new { symbol = "BTC-USDT", side = "buy", tradeId, price, size, time = 10, ts = 10 }));
            }

            var trade = Assert.Single(rig.Sink.TakeData().OfType<TradeTick>());
            Assert.Equal(("c", 80m, 4m), (trade.TradeId.Value, trade.Price.Value, trade.Size.Value));
        }

        [Fact]
        public async Task Issue4363_Disconnected_candle_is_discarded_before_next_rollover()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            await rig.Client.SubscribeAsync(Commands.Bars(_candleSeries), default);
            var update = OfflineVenue.Delegate<Action<string, JsonElement>>(rig.Client, "HandleCandle");
            void Candle(long time, int price) => update("/market/candles:BTC-USDT_1min",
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
        public async Task Issue5466_Trade_limit_follows_anchor_and_inclusive_nanosecond_bounds()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var trades = Enumerable.Range(1, 6).Reverse().Select(i => new
            {
                time = i, ts = i, sequence = $"T{i}", tradeId = $"T{i}", price = 3 + i, size = 5, side = "buy", symbol = "BTC-USDT",
            });
            rig.Server.Handler = new Routes().On("GET", "/api/v1/market/histories",
                KucoinPayloads.Envelope(JsonSerializer.Serialize(trades))).Handle;
            await rig.Client.RequestAsync(Commands.RequestTrades(_btc, new(2), new(5), 2), default);
            Assert.Equal(["T2", "T3"], (await rig.Sink.NextResponseAsync()).Data.Cast<TradeTick>().Select(x => x.TradeId.Value));
            await rig.Client.RequestAsync(Commands.RequestTrades(_btc, null, new(5), 2), default);
            Assert.Equal(["T4", "T5"], (await rig.Sink.NextResponseAsync()).Data.Cast<TradeTick>().Select(x => x.TradeId.Value));
        }

        [Fact]
        public async Task Issue3508_Inclusive_last_open_does_not_stop_reverse_paging()
        {
            var ends = new List<long>();
            await using Rig rig = await new Rig(r =>
            {
                ends.Add(long.Parse(r.Query("endAt")!, CultureInfo.InvariantCulture));
                long first = FormingStart - Minute;
                long[] page = ends.Count == 1 ? [first] : [first - Minute, first - 2 * Minute];
                return StubResponse.Json(KucoinPayloads.Envelope(CandleRows(page)));
            }).ConnectAsync();

            // The first HTTP window rounds its end up to the exact opening second.
            await rig.Client.RequestAsync(Commands.RequestBars(_candleSeries, null, At(FormingStart - Minute).AddNanos(-1), 2), default);
            var bars = (await rig.Sink.NextResponseAsync()).Data.Cast<Bar>().ToArray();
            Assert.Equal([At(FormingStart - 2 * Minute), At(FormingStart - Minute)], bars.Select(x => x.EventTime));
            Assert.All(bars, b => Assert.Equal(2m, b.Volume.Value));
            Assert.Equal([FormingStart - Minute, FormingStart - Minute - 1], ends);
        }

        [Fact]
        public async Task Issue4604_Recent_search_crosses_a_whole_empty_window()
        {
            long t = FormingStart - 1550 * Minute;
            await using Rig rig = await new Rig(Written((t, "70"), (t + Minute, "75"))).ConnectAsync();
            await rig.Client.RequestAsync(Commands.RequestBars(_candleSeries, null, null, 2), default);
            var bars = (await rig.Sink.NextResponseAsync()).Data.Cast<Bar>().ToArray();
            Assert.Equal([70m, 75m], bars.Select(x => x.Close.Value));
            Assert.Equal([At(t + Minute), At(t + 2 * Minute)], bars.Select(x => x.EventTime));
            Assert.All(bars, x => Assert.Equal(2m, x.Volume.Value));
        }

        [Fact]
        public async Task Issue5452_Seed_keeps_the_trades_that_preceded_the_mid_minute_subscription()
        {
            await using Rig rig = await new Rig(_ => StubResponse.Json(KucoinPayloads.Envelope(
                """[["1699999980","105","111","115","104","17","1800"],["1699999920","98","100","101","96","1","99"]]"""))).ConnectAsync();
            await rig.Client.SubscribeAsync(Commands.Bars(_candleSeries), default);
            await OfflineVenue.Delegate<Func<CandleSeries, CancellationToken, Task>>(rig.Client, "SeedAsync")(_candleSeries, default);
            await rig.Session.SendTextAsync(KucoinPayloads.Candle(FormingStart + Minute, "111", "112", "112", "110", "1"));
            Bar bar = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());
            Assert.Equal((105m, 115m, 104m, 111m, 17m), (bar.Open.Value, bar.High.Value, bar.Low.Value, bar.Close.Value, bar.Volume.Value));
        }

        // KuCoin spot opens its weeks on Thursday (the Unix epoch's weekday), unlike its futures weeks.
        [Fact]
        public async Task Spot_week_history_adds_no_bar_between_the_venues_thursday_weeks()
        {
            DateTimeOffset week = new(2026, 11, 5, 0, 0, 0, TimeSpan.Zero);
            var series = CandleSeries.Parse("bx-candle:v2/KUCOIN/BTC-USDT/week/1/last/provider");
            await using Rig rig = await new Rig(Written(
                (week.ToUnixTimeSeconds(), "50"),
                (week.AddDays(7).ToUnixTimeSeconds(), "60"),
                (week.AddDays(14).ToUnixTimeSeconds(), "70"))).ConnectAsync();
            rig.TradingRuntime.Clock.SetTime(UnixNanos.FromDateTimeOffset(week.AddDays(22)));
            await rig.Client.RequestAsync(Commands.RequestBars(series, UnixNanos.FromDateTimeOffset(week.AddDays(8)), null, null), default);
            var bars = (await rig.Sink.NextResponseAsync()).Data.Cast<Bar>().ToArray();
            Assert.Equal([UnixNanos.FromDateTimeOffset(week.AddDays(14)), UnixNanos.FromDateTimeOffset(week.AddDays(21))], bars.Select(x => x.EventTime));
            Assert.Equal([60m, 70m], bars.Select(x => x.Close.Value));
        }

        [Fact]
        public async Task Spot_week_seeded_on_a_monday_keeps_the_venues_current_week()
        {
            DateTimeOffset week = new(2026, 11, 19, 0, 0, 0, TimeSpan.Zero);
            var series = CandleSeries.Parse("bx-candle:v2/KUCOIN/BTC-USDT/week/1/last/provider");
            await using Rig rig = await new Rig(Written((week.ToUnixTimeSeconds(), "100"))).ConnectAsync();
            rig.TradingRuntime.Clock.SetTime(UnixNanos.FromDateTimeOffset(week.AddDays(4)));
            await rig.Client.SubscribeAsync(Commands.Bars(series), default);
            await OfflineVenue.Delegate<Func<CandleSeries, CancellationToken, Task>>(rig.Client, "SeedAsync")(series, default);
            var update = OfflineVenue.Delegate<Action<string, JsonElement>>(rig.Client, "HandleCandle");
            update("/market/candles:BTC-USDT_1week", JsonSerializer.SerializeToElement(new { candles = new long[] { week.ToUnixTimeSeconds(), 100, 105, 108, 99, 7 } }));
            update("/market/candles:BTC-USDT_1week", JsonSerializer.SerializeToElement(new { candles = new long[] { week.AddDays(7).ToUnixTimeSeconds(), 105, 106, 106, 105, 1 } }));
            var closed = Assert.Single(rig.Sink.TakeData().OfType<Bar>());
            Assert.Equal(UnixNanos.FromDateTimeOffset(week.AddDays(7)), closed.EventTime);
            Assert.Equal((105m, 7m), (closed.Close.Value, closed.Volume.Value));
        }

        [Theory]
        [InlineData("month", "1month", 1)]
        [InlineData("week", "1week", 22)]
        public async Task Issue3608_Stream_and_history_close_on_the_same_calendar_boundary(string unit, string channel, int day)
        {
            DateTimeOffset start = new(2024, 2, day, 0, 0, 0, TimeSpan.Zero);
            DateTimeOffset next = day == 1 ? start.AddMonths(1) : start.AddDays(7);
            var series = CandleSeries.Parse($"bx-candle:v2/KUCOIN/BTC-USDT/{unit}/1/last/provider");
            await using Rig rig = await new Rig(Written((start.ToUnixTimeSeconds(), "120"))).ConnectAsync();
            rig.TradingRuntime.Clock.SetTime(UnixNanos.FromDateTimeOffset(start.AddDays(2)));
            await rig.Client.SubscribeAsync(Commands.Bars(series), default);
            await OfflineVenue.Delegate<Func<CandleSeries, CancellationToken, Task>>(rig.Client, "SeedAsync")(series, default);
            var update = OfflineVenue.Delegate<Action<string, JsonElement>>(rig.Client, "HandleCandle");
            update("/market/candles:BTC-USDT_" + channel, JsonSerializer.SerializeToElement(new { candles = new long[] { start.ToUnixTimeSeconds(), 114, 120, 122, 114, 2 } }));
            update("/market/candles:BTC-USDT_" + channel, JsonSerializer.SerializeToElement(new { candles = new long[] { next.ToUnixTimeSeconds(), 120, 121, 121, 120, 1 } }));
            var closed = Assert.Single(rig.Sink.TakeData().OfType<Bar>());
            Assert.Equal(UnixNanos.FromDateTimeOffset(next), closed.EventTime);
            rig.TradingRuntime.Clock.SetTime(UnixNanos.FromDateTimeOffset(next.AddHours(1)));
            await rig.Client.RequestAsync(Commands.RequestBars(series, UnixNanos.FromDateTimeOffset(start.AddDays(1)), null, 1), default);
            var history = Assert.Single((await rig.Sink.NextResponseAsync()).Data.Cast<Bar>());
            Assert.Equal(closed.EventTime, history.EventTime);
            Assert.Equal(closed.Volume, history.Volume);
        }
    }
}
