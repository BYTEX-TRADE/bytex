using Babyhex7.BookPressure.Prep;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;

namespace Babyhex7.LiquidityGatedBookPressure.Tests;

// Rows are written in the vendor's column order: exchange,symbol,timestamp,local_timestamp, then per level
// asks[i].price,asks[i].amount,bids[i].price,bids[i].amount. Two levels are enough to test the reading.
public sealed class SnapshotSamplerTests
{
    private static readonly MarketKey Btc = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT");

    private static string[] Row(long micros, string a0, string a0q, string b0, string b0q, string a1 = "", string a1q = "", string b1 = "", string b1q = "") =>
        ["binance", "BTCUSDT", micros.ToString(System.Globalization.CultureInfo.InvariantCulture), (micros + 7).ToString(System.Globalization.CultureInfo.InvariantCulture),
            a0, a0q, b0, b0q, a1, a1q, b1, b1q];

    [Fact]
    public void Keeps_the_last_row_of_each_second_with_its_own_timestamp()
    {
        SnapshotSampler sampler = new(Btc, TimeSpan.FromSeconds(1), pricePrecision: 2, sizePrecision: 5);

        Assert.Null(sampler.Add(Row(1_000_100, "100.01", "1", "100.00", "2")));
        Assert.Null(sampler.Add(Row(1_500_000, "100.02", "3", "100.01", "4")));
        OrderBookDepth? first = sampler.Add(Row(2_000_000, "100.05", "5", "100.04", "6"));

        Assert.NotNull(first);
        Assert.Equal(1_500_000_000L, first.EventTime.Value);
        Assert.Equal(1_500_007_000L, first.CreatedTime.Value);
        Assert.Equal(100.02m, first.Asks[0].Price.Value);
        Assert.Equal(4m, first.Bids[0].Size.Value);
        Assert.Equal(1UL, first.Sequence);

        OrderBookDepth? last = sampler.Flush();
        Assert.NotNull(last);
        Assert.Equal(2_000_000_000L, last.EventTime.Value);
        Assert.Equal(2UL, last.Sequence);
        Assert.Equal(3, sampler.RowsRead);
    }

    [Fact]
    public void An_empty_level_ends_that_side_of_the_ladder()
    {
        SnapshotSampler sampler = new(Btc, TimeSpan.FromSeconds(1), 2, 5);
        sampler.Add(Row(1_000_000, "100.01", "1", "100.00", "2", a1: "", a1q: "", b1: "99.99", b1q: "3"));

        OrderBookDepth snapshot = sampler.Flush()!;

        Assert.Single(snapshot.Asks);
        Assert.Equal(2, snapshot.Bids.Count);
        Assert.Equal(99.99m, snapshot.Bids[1].Price.Value);
        Assert.Equal(RecordFlags.Snapshot, snapshot.Flags);
    }

    [Fact]
    public void Rows_out_of_time_order_are_refused()
    {
        SnapshotSampler sampler = new(Btc, TimeSpan.FromSeconds(1), 2, 5);
        sampler.Add(Row(2_000_000, "100.01", "1", "100.00", "2"));

        Assert.Throws<InvalidDataException>(() => sampler.Add(Row(1_000_000, "100.01", "1", "100.00", "2")));
    }
}
