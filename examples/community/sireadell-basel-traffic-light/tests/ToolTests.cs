using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Sireadell.BaselTrafficLight.Tool;

namespace Sireadell.BaselTrafficLight.Tests;

public sealed class ToolTests
{
    // Written for these tests; the prices are made up.
    [Theory]
    [InlineData("1735603200000,100.10,110.20,90.30,105.40,1234.567891,1735689599999,1,2,3,4,0", "2025-01-01T00:00:00")]
    [InlineData("1735689600000000,100.10,110.20,90.30,105.40,1234.567891,1735775999999999,1,2,3,4,0", "2025-01-02T00:00:00")]
    public void A_kline_line_in_either_time_unit_is_stamped_at_the_end_of_its_day(string line, string end)
    {
        CurrencyPair pair = Binance.Pair("BTCUSDT");
        CandleSeries series = Binance.Series(pair);

        Bar bar = Assert.NotNull(Binance.Parse(line, pair, series));

        Assert.Equal(DateTime.Parse(end, CultureInfo.InvariantCulture), bar.EventTime.ToDateTimeUtc());
        Assert.Equal(100.10m, bar.Open.Value);
        Assert.Equal(110.20m, bar.High.Value);
        Assert.Equal(90.30m, bar.Low.Value);
        Assert.Equal(105.40m, bar.Close.Value);
        Assert.Equal(1234.56789m, bar.Volume.Value);
        Assert.Equal("bx-candle:v2/BINANCE/BTCUSDT/day/1/last/provider", series.ToString());
        Assert.Equal(series, CandleSeries.Parse(series.ToString()));
    }

    [Fact]
    public void A_header_line_is_skipped()
    {
        CurrencyPair pair = Binance.Pair("ETHUSDT");

        Assert.Null(Binance.Parse("open_time,open,high,low,close,volume", pair, Binance.Series(pair)));
    }

    /// <summary>Pass mark 1 on written candles: the second working of the rule, which shares no code with the strategy, trades the same.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_second_working_makes_the_same_trades_as_the_strategy(bool crash)
    {
        List<decimal> closes = crash ? [.. Candles.Swing(320), .. Enumerable.Repeat(30_000m, 20)] : [.. Candles.TenWorseningFalls()];
        List<Bar> bars = Candles.Path(closes);
        BacktestResult result = Candles.Run(bars);

        List<Day> days = [.. bars.Select(b => new Day(b.EventTime.Value, b.Open.Value, b.High.Value, b.Low.Value, b.Close.Value))];
        (List<Row> rows, List<Trade> trades) = Expected.Work(days, 100_000m, 0.000001m, 0.01m);

        Assert.Equal(trades, result.Fills.Select(f => new Trade(f.EventTime.Value, f.Side == OrderSide.Buy, f.LastQty.Value, f.LastPx.Value)).ToList());
        Assert.InRange(result.EquityCurves[Currencies.USDT][^1].Equity - rows[^1].Equity, -0.01m, 0.01m);
    }

    [Theory]
    [InlineData(1000, 9, 1000, 40, "NOT ENOUGH EVIDENCE")]
    [InlineData(1000, 40, 1000, 9, "NOT ENOUGH EVIDENCE")]
    [InlineData(1000, 10, 1000, 15, "PASS")]
    [InlineData(1000, 10, 1000, 14, "FAIL")]
    public void The_premise_mark_needs_ten_misses_on_each_side_and_a_rate_half_as_high_again(
        int greenDays, int greenMisses, int otherDays, int otherMisses, string verdict) =>
        Assert.Equal(verdict, new Compare.Premise(greenDays, greenMisses, otherDays, otherMisses).Verdict());
}
