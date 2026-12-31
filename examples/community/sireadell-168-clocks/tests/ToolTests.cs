using Bytex.Core.Model;
using System.Globalization;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Sireadell.Clocks168.Tool;

namespace Sireadell.Clocks168.Tests;

// The importer's line reader and the arithmetic that judges the marks.
public sealed class ToolTests
{
    private static RunFigures Figures(decimal final, decimal yearly = 10m, decimal drawdown = 40m, decimal fees = 100m) =>
        new("single", 0, 0, final, yearly, drawdown, fees, 10);

    [Theory]
    [InlineData("BTCUSDT", "1735689600000,93576.00,94509.42,93489.03,94401.14,755.99010,1735693199999", "94401.14", "755.99010")]
    [InlineData("ETHUSDT", "1735689600000000,3337.78,3365.71,3335.84,3363.70,9271.12345,1735693199999999", "3363.70", "9271.1234")]
    public void A_kline_is_stamped_at_the_end_of_its_hour_in_either_time_unit(string symbol, string line, string close, string volume)
    {
        CurrencyPair pair = Binance.Pair(symbol);
        CandleSeries series = new(pair.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

        Bar bar = Binance.Parse(line, pair, series)!.Value;

        // 1735689600 is 2025-01-01 00:00 UTC, a Wednesday; the candle ends at 01:00, which is clock 49.
        Assert.Equal(1_735_693_200_000_000_000L, bar.EventTime.Value);
        Assert.Equal(49, ClockRule.ClockOf(bar.EventTime.Value / 3_600_000_000_000L));
        Assert.Equal(decimal.Parse(close, CultureInfo.InvariantCulture), bar.Close.Value);
        Assert.Equal(decimal.Parse(volume, CultureInfo.InvariantCulture), bar.Volume.Value);   // rounded down to the pair's lot
    }

    [Fact]
    public void A_header_line_is_skipped()
    {
        CurrencyPair pair = Binance.Pair("BTCUSDT");
        CandleSeries series = new(pair.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

        Assert.Null(Binance.Parse("open_time,open,high,low,close,volume,close_time", pair, series));
    }

    [Fact]
    public void Percentiles_are_read_straight_between_neighbours()
    {
        decimal[] values = [40m, 10m, 30m, 20m];

        Assert.Equal(25m, Marks.Percentile(values, 0.5m));     // position 1.5: half way from 20 to 30
        Assert.Equal(11.5m, Marks.Percentile(values, 0.05m));  // position 0.15: 10 + 0.15 x 10
        Assert.Equal(40m, Marks.Percentile(values, 1m));
    }

    [Fact]
    public void The_marks_are_judged_at_the_limits_the_readme_names()
    {
        // 101 finals from 100,000 to 200,000 in steps of 1,000: 5th 105,000, median 150,000, 95th 195,000, gap 90,000.
        RunFigures[] singles = [.. Enumerable.Range(0, 101).Select(i => Figures(100_000m + (1_000m * i)))];

        IReadOnlyList<Mark> marks = Marks.Judge(Figures(150_000m, 9.0m, 40m, 150m), Figures(150_000m), Figures(172_500m), singles);

        Assert.Equal(5, marks.Count);
        Assert.True(marks[0].Passed);    // 90,000 against 20 % of 150,000 = 30,000
        Assert.Equal(90_000m, marks[0].Measured);
        Assert.False(marks[1].Passed);   // 22,500 is exactly a quarter of 90,000, and the mark asks for less
        Assert.True(marks[2].Passed);    // exactly 1.0 point under the median of 10
        Assert.True(marks[3].Passed);    // equal to the median drawdown
        Assert.True(marks[4].Passed);    // exactly 1.5 times the median fees

        IReadOnlyList<Mark> worse = Marks.Judge(Figures(150_000m, 8.99m, 40.01m, 150.01m), Figures(150_000m), Figures(172_499m), singles);
        bool[] expected = [true, true, false, false, false];
        bool[] passed = [.. worse.Select(m => m.Passed)];
        Assert.Equal(expected, passed);
    }

    [Fact]
    public void A_yearly_return_compounds()
    {
        // 21 % over two years of 365.25 days is 10 % a year.
        Assert.Equal(10.0, (double)Marks.Yearly(100_000m, 121_000m, 2 * 365.25 * 86_400), 6);
    }

    [Fact]
    public void A_quoted_column_may_hold_a_comma()
    {
        string[] expected = ["0", "a,b", "say \"x\"", ""];
        string[] fields = [.. Marks.Fields("0,\"a,b\",\"say \"\"x\"\"\",")];
        Assert.Equal(expected, fields);
    }
}
