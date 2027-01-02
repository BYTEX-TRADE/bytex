using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Tardis;

public sealed partial class TardisDataClientTests
{
    public sealed class BatchTwo
    {
        private const long First = 1_585_699_200_000_000;
        private static string Row(int micros, string fields) => FormattableString.Invariant($"x,s,{First + micros},{First + micros},{fields}\n");
        private static LoopbackServer Fixture(string csv) => new(_ => StubResponse.Binary(Gzip("header\n" + csv)));

        private static async Task<OrderBookDelta[]> Deltas(string csv, int from = 0, int to = 200)
        {
            await using var server = Fixture(csv);
            var (owner, client, _) = Client(server);
            using var runtime = owner;
            try
            {
                var data = await client.LoadBookDeltasAsync(_perpId, UnixNanos.FromMicroseconds(First + from), UnixNanos.FromMicroseconds(First + to), default);
                return data.Cast<OrderBookDelta>().ToArray();
            }
            finally { client.Dispose(); }
        }

        [Fact]
        public async Task Issue3700_Late_pre_window_deletion_is_applied_to_the_initial_book()
        {
            var book = await Deltas(Row(10, "true,bid,50,2") + Row(11, "true,ask,60,1")
                + Row(90, "false,ask,60,3") + Row(30, "false,bid,50,0"), from: 50);
            Assert.DoesNotContain(book, delta => delta.Order.Price.Value == 50m);
            Assert.Equal(new[] { BookAction.Add, BookAction.Update }, book.Select(delta => delta.Action));
        }

        [Fact]
        public async Task An_update_that_shrinks_a_level_below_one_size_step_takes_it_off_the_book()
        {
            var book = await Deltas(Row(10, "true,bid,50,2") + Row(11, "true,ask,60,1") + Row(20, "false,bid,50,0.0004"));
            Assert.Equal(new[] { BookAction.Add, BookAction.Add, BookAction.Delete }, book.Select(delta => delta.Action));
            Assert.Equal(50m, book[^1].Order.Price.Value);
        }

        [Fact]
        public async Task A_level_shrunk_below_one_size_step_before_the_window_is_not_in_the_opening_book()
        {
            var book = await Deltas(Row(10, "true,bid,50,2") + Row(11, "true,ask,60,1")
                + Row(20, "false,bid,50,0.0004") + Row(90, "false,ask,60,3"), from: 50);
            Assert.DoesNotContain(book, delta => delta.Order.Price.Value == 50m);
        }

        [Fact]
        public async Task A_snapshot_level_below_one_size_step_is_left_out()
        {
            var book = await Deltas(Row(10, "true,bid,50,2") + Row(11, "true,bid,49,0.0004") + Row(12, "true,ask,60,1"));
            Assert.Equal(new[] { 50m, 60m }, book.Select(delta => delta.Order.Price.Value));
        }

        [Fact]
        public async Task Issue4699_Unknown_book_tokens_and_blank_lines_leave_valid_levels_intact()
        {
            var data = await Deltas(Row(10, "true,bid,50,1") + Row(12, "invalid,ask,60,1")
                + Row(13, "true,unexpected,70,1") + "   \n" + Row(14, "false,bid,51,3"));
            Assert.Equal(new[] { 50m, 51m }, data.Select(d => d.Order.Price.Value));
        }

        [Theory]
        [InlineData("0")]
        [InlineData("-4")]
        public async Task Issue4725_Invalid_ladder_slot_does_not_hide_deeper_liquidity(string amount)
        {
            await using var server = Fixture(Row(20, $"70,{amount},50,1,71,3,49,2"));
            var (owner, client, _) = Client(server);
            using var runtime = owner;
            try
            {
                var depths = await client.LoadBookSnapshotsAsync(_perpId, _dayStart, _dayStart.Add(TimeSpan.FromSeconds(1)), 1, default);
                var snapshot = Assert.IsType<OrderBookDepth>(Assert.Single(depths));
                Assert.Equal(71m, Assert.Single(snapshot.Asks).Price.Value);
                Assert.Equal(2, snapshot.Bids.Count);
            }
            finally { client.Dispose(); }
        }

        [Fact]
        public async Task Issue4727_An_out_of_range_separator_preserves_the_next_snapshot_clear()
        {
            var book = await Deltas(Row(10, "true,bid,50,1") + Row(250, "false,bid,48,3") + Row(40, "true,ask,60,2"));
            Assert.Equal(new[] { BookAction.Add, BookAction.Clear, BookAction.Add }, book.Select(d => d.Action));
            Assert.DoesNotContain(book, delta => delta.EventTime > UnixNanos.FromMicroseconds(First + 200));
        }

        [Theory]
        [InlineData("trades")]
        [InlineData("quotes")]
        [InlineData("incremental_book_L2")]
        public async Task Issue4906_Truncated_records_name_the_dataset_and_row(string dataType)
        {
            await using var server = Fixture(Row(10, "x,ask,42"));
            var (owner, client, _) = Client(server);
            using var runtime = owner;
            try
            {
                var end = _dayStart.Add(TimeSpan.FromSeconds(1));
                Task Load() => dataType switch
                {
                    "trades" => client.LoadTradesAsync(_perpId, _dayStart, end, 1, default),
                    "quotes" => client.LoadQuotesAsync(_perpId, _dayStart, end, 1, default),
                    _ => client.LoadBookDeltasAsync(_perpId, _dayStart, end, default),
                };
                var error = await Assert.ThrowsAsync<FormatException>(Load);
                Assert.Contains(dataType, error.Message, StringComparison.Ordinal);
                Assert.Contains("row 1", error.Message, StringComparison.Ordinal);
            }
            finally { client.Dispose(); }
        }

        [Fact]
        public async Task Issue5143_Invalid_resting_price_and_negative_amount_leave_only_genuine_deletion()
        {
            var book = await Deltas(Row(10, "true,bid,30,1") + Row(12, "true,ask,0,3") + Row(14, "false,bid,42,-5")
                + Row(18, "false,bid,30,0"));
            Assert.Equal(new[] { BookAction.Add, BookAction.Delete }, book.Select(d => d.Action));
            Assert.All(book, d => Assert.Equal(30m, d.Order.Price.Value));
            await using var server = Fixture(Row(20, "0,3,30,1"));
            var (owner, client, _) = Client(server);
            using var runtime = owner;
            try
            {
                var depths = await client.LoadBookSnapshotsAsync(_perpId, _dayStart, _dayStart.Add(TimeSpan.FromSeconds(1)), 1, default);
                Assert.Empty(Assert.IsType<OrderBookDepth>(Assert.Single(depths)).Asks);
            }
            finally { client.Dispose(); }
        }
    }
}
