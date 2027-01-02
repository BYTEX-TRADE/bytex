using Bytex.Core.Model.Data;
using Sireadell.PokerRegret.Tool;

namespace Sireadell.PokerRegret.Tests;

public sealed class ToolTests
{
    [Fact]
    public void The_replay_values_both_coins_and_counts_the_fees()
    {
        List<Bar> bars = Market.Days((100m, 10m), (120m, 10m));
        SavedFill[] fills =
        [
            new(Market.At(1, 1), 0, true, 2m, 100m, 1m, false),
            new(Market.At(1, 1), 1, true, 10m, 10m, 1m, false),
            new(Market.At(2, 24), 0, false, 1m, 121m, 1m, false),   // outside its candle
        ];

        (IReadOnlyList<Point> points, int inside) = Replay.Walk(
            1_000m, fills, [.. bars.Where(b => b.CandleSeries == Market.BtcCandles)], [.. bars.Where(b => b.CandleSeries == Market.EthCandles)]);

        Assert.Equal(998m, points[0].Equity);
        Assert.Equal(200m / 998m, points[0].BtcShare);
        Assert.Equal(1_038m, points[46].Equity);
        Assert.Equal(1_038m, points[47].Equity);     // sold one at 121 instead of 120, and paid 1
        Assert.Equal(3m, points[47].FeesSoFar);
        Assert.Equal(2, inside);
    }

    [Fact]
    public void The_ledger_is_compared_with_the_candles()
    {
        List<Bar> bars = Market.Days((100m, 10m), (110m, 10.5m), (99m, 10.5m));
        Bar[] btc = [.. bars.Where(b => b.CandleSeries == Market.BtcCandles)];
        Bar[] eth = [.. bars.Where(b => b.CandleSeries == Market.EthCandles)];
        long day = (Sample.Start / DayClock.Nanos) + 1;
        RegretBook book = new();
        LedgerRow[] rows = [book.Learn(day, 0.10m, 0.05m), book.Learn(day + 1, -0.10m, 0m)];

        Assert.Empty(Promise.AgainstPrices(rows, btc, eth));
        Assert.Single(Promise.AgainstPrices([rows[0], rows[1] with { Moves = [0m, -0.11m, 0m] }], btc, eth));
    }

    [Fact]
    public void Return_and_drawdown_are_read_from_the_equity()
    {
        // Best 120, then 90: a fall of a quarter. The end is 110.
        Performance p = Performance.Of(100m, [120m, 90m, 110m]);

        Assert.Equal(new Performance(10m, 25m), p);
        Assert.Equal(0.4m, p.Ratio);
        Assert.True(p.Beats(new Performance(9m, 25m)));
        Assert.False(p.Beats(p));
        Assert.False(new Performance(-10m, 40m).Beats(new Performance(-10m, 20m)));   // -0.25 is above -0.5, and worse
    }

    [Fact]
    public void Binance_lines_are_stamped_at_the_end_of_their_hour_in_both_time_formats()
    {
        Bar old = Binance.Parse("1514764800000,733.01,734.52,731.00,733.50,10.12345,1514768399999", Market.Eth, Market.EthCandles)!.Value;
        Bar recent = Binance.Parse("1735689600000000,3337.78,3365.71,3335.84,3363.70,6.5,1735693199999999", Market.Eth, Market.EthCandles)!.Value;

        Assert.Equal(1_514_768_400_000_000_000L, old.EventTime.Value);      // 2018-01-01 01:00
        Assert.Equal(1_735_693_200_000_000_000L, recent.EventTime.Value);   // 2025-01-01 01:00
        Assert.Null(Binance.Parse("open_time,open,high,low,close,volume", Market.Eth, Market.EthCandles));
        Assert.Throws<ArgumentException>(() => Binance.Pair("DOGEUSDT"));
    }
}
