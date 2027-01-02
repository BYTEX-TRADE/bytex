using System.Globalization;
using System.Text.RegularExpressions;
using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = (E3 - previous E3) / previous E3 * 100, where E3 is an EMA of an EMA of an EMA of the price. Every stage is
// seeded with the first price, and the first change compares inputs N and N + 1.
//
// Expected values come from two calculations that share no method: exact fractions from the definition
// (Support/trix_reference.py prints them) and one weighted sum without any running average (Reference.ThirdEma).
// A third check uses values printed by the TA-Lib library.
public class TrixTests
{
    private const string Exact5 =
        "0.192367219674591086411503 0.268777934047719302265850 0.301053559737097676511931 0.326527880023326024899991 " +
        "0.368556280840886373597078 0.408183563126402937122829 0.420762083785356843222649 0.397124962790293733057959 " +
        "0.318201262846864146646380 0.163519049963847639050152 0.024485908915383227301688 -0.096652966243733011256004 " +
        "-0.208526891494875572336395 -0.297518316240673795943542 -0.384651344642836440239056 -0.492957989450613128996356 " +
        "-0.623906103627250015781373 -0.772738281016338175842584 -0.863856302763552184867668 -0.926786767464647359133980 " +
        "-0.992310870231285287652250 -0.981090926909068159541115 -0.907505700673171850768285 -0.780285908701827214098498 " +
        "-0.584009575494897716483188 -0.385870430144654707565242 -0.245314991717492374661793 -0.144519513153606388728857 " +
        "-0.094436137770491603071379 -0.038574742218887591058858 0.012669290578910604667379 0.065331849197272290693934 " +
        "0.107003868948173966382468 0.105368328654006180917158 0.111048070242437610735524";

    private const string Exact15 =
        "0.131173290956155676998432 0.126230909155513346394159 0.116460112890040138905530 0.102798766268435984207063 " +
        "0.084874080089936217388621 0.061636511920756202530484 0.032482955071343070350527 -0.002919476547586495250847 " +
        "-0.041054729835964059233432 -0.081532718477582694103369 -0.124783473057992127585452 -0.166512050405720460837553 " +
        "-0.204832410439443386434674 -0.237874101811969470237086 -0.262746356664700265840953 -0.280141386632468563057524 " +
        "-0.292331550548944678353735 -0.299734292682466723014770 -0.303946973210429062420043 -0.303756365480035091450459 " +
        "-0.299696112425220592344221 -0.291795940503498620203617 -0.280839277531338315063926 -0.269014235308529773244091 " +
        "-0.255390746128607062738238";

    [Fact]
    public void Starter_issue_example()
    {
        // The three averages end at 12, 10 and 9, and the third was 8 before: 9 / 8 - 1 = 12.5 %.
        Trix trix = Feed(3, 8m, 8m, 8m, 8m, 8m, 8m, 8m, 16m);

        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 0.5
        // x     8   16  32  16    0
        // EMA1  8   12  22  19    9.5
        // EMA2  8   10  16  17.5  13.5
        // EMA3  8   9   12.5 15   14.25
        // TRIX  -   -   -   20    -5
        Trix trix = Feed(3, 8m, 16m, 32m, 16m);
        Assert.Equal(20m, trix.Value);

        trix.UpdateRaw(0m);
        Assert.Equal(-5m, trix.Value);
    }

    [Theory]
    [InlineData(5, Exact5)]
    [InlineData(Trix.DefaultPeriod, Exact15)]
    public void Values_match_exact_fractions(int period, string expected)
    {
        decimal[] want = Series.Parse(expected);
        decimal[] got = Readings(period, Series.Closes);

        Assert.Equal(want.Length, got.Length);
        for (int i = 0; i < want.Length; i++)
        {
            Check.Close(want[i], got[i], because: $"input {period + 1 + i}");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(15)]
    public void Values_match_the_weighted_sum_on_every_input(int period)
    {
        decimal[] closes = Series.Closes;
        Trix trix = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);

            Assert.True(trix.HasInputs);
            Assert.Equal(i >= period, trix.IsInitialized);
            decimal from = i == 0 ? 0m : Reference.ThirdEma(closes, period, i - 1);
            decimal want = i < period ? 0m : (Reference.ThirdEma(closes, period, i) - from) / from * 100m;
            Check.Close(want, trix.Value, because: $"input {i + 1}");
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(15)]
    [InlineData(50)]
    public void Rounding_does_not_build_up_over_a_long_run(int period)
    {
        decimal[] closes = [.. Enumerable.Repeat(Series.Closes, 125).SelectMany(c => c)];
        decimal[] got = Readings(period, closes);

        for (int i = closes.Length - 40; i < closes.Length; i++)
        {
            decimal from = Reference.ThirdEma(closes, period, i - 1);
            Check.Close((Reference.ThirdEma(closes, period, i) - from) / from * 100m, got[i - period], because: $"input {i + 1} of 5000");
        }
    }

    [Theory]
    [InlineData(5, "0.4450131759002 0.7022892138297 0.2282897481133 0.2668866781345")]
    [InlineData(Trix.DefaultPeriod, "0.3754446834292 0.2415948395576 0.3581436139687 0.2421647525998")]
    public void Agrees_with_the_TA_Lib_library_once_both_have_settled(int period, string fromTaLib)
    {
        // Printed by TA-Lib 0.8.4 itself (trix_reference.py talib). It starts later and differently, and works in doubles.
        decimal[] prices = [.. Enumerable.Range(0, 400).Select(i => 100m + ((((7 * i * i) + (13 * i)) % 97) * 0.25m) + (i % 50 * 0.5m))];
        decimal[] got = Readings(period, prices);

        foreach ((int input, decimal want) in new[] { 250, 300, 350, 400 }.Zip(Series.Parse(fromTaLib)))
        {
            Check.Close(want, got[input - 1 - period], 0.0000000001m, $"input {input}");
        }
    }

    [Fact]
    public void The_table_in_the_guide_is_what_this_class_does()
    {
        // docs/concepts/indicators.md, "TRIX: ready is not settled". Each number is worked out again from TRIX readings.
        decimal[] moves = Moves(Trix.DefaultPeriod);
        List<decimal> onePercentHigher = [1m];
        while (onePercentHigher.Count < 60) { onePercentHigher.Add(onePercentHigher[^1] * 1.01m); }

        decimal[] rising = Readings(Trix.DefaultPeriod, [.. onePercentHigher]);
        MatchCollection rows = Regex.Matches(Guide(), @"^\| (\d+) \| ([\d.]+)% \| ([\d.]+)% \| ([\d.]+)% \|\r?$", RegexOptions.Multiline);

        Assert.Equal(["16", "30", "45", "60"], rows.Select(r => r.Groups[1].Value));
        foreach (Match row in rows)
        {
            int prices = int.Parse(row.Groups[1].Value, CultureInfo.InvariantCulture);
            Assert.Equal(row.Groups[2].Value, Text(WrongWay(moves, prices), "0.0"));
            Assert.Equal(row.Groups[3].Value, Text(100m * (1m - moves.Take(prices - 1).Sum()), "0.0"));
            Assert.Equal(row.Groups[4].Value, Text(rising[prices - Trix.DefaultPeriod - 1], "0.00"));
        }

        Assert.Contains($"Here it is wrong in {Text(WrongWay(moves, 3 * Trix.DefaultPeriod - 1), "0.0")}% on the same input", Guide(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(5, 24.1)]
    [InlineData(9, 26.3)]
    [InlineData(14, 27.3)]
    [InlineData(15, 27.5)]
    [InlineData(30, 28.3)]
    [InlineData(50, 28.6)]
    public void Four_times_the_period_is_enough_history_for_any_usual_period(int period, double atFirstReading)
    {
        decimal[] moves = Moves(period);

        Assert.Equal((decimal)atFirstReading, Math.Round(WrongWay(moves, period + 1), 1));
        Assert.Equal(0.6m, Math.Round(WrongWay(moves, 4 * period), 1));
    }

    [Theory]
    [InlineData("1000000000000")]
    [InlineData("0.00000001")]
    [InlineData("-1")]
    public void The_unit_of_the_price_does_not_matter(string factor)
    {
        decimal scale = Series.Parse(factor)[0];
        decimal[] want = Readings(5, Series.Closes);
        decimal[] got = Readings(5, [.. Series.Closes.Select(c => c * scale)]);

        for (int i = 0; i < want.Length; i++)
        {
            Check.Close(want[i], got[i], because: $"reading {i + 1}");
        }
    }

    [Fact]
    public void With_a_period_of_one_it_is_the_one_step_rate_of_change()
    {
        Trix trix = new(1);
        RateOfChange roc = new(1);

        foreach (decimal price in new[] { 4m, 5m, 0m, 3m, -6m, -9m, 0m, 0m, 2m, 1m })
        {
            trix.UpdateRaw(price);
            roc.UpdateRaw(price);

            Assert.Equal(roc.Value, trix.Value);
            Assert.Equal(roc.IsInitialized, trix.IsInitialized);
        }
    }

    [Fact]
    public void A_constant_price_reads_exactly_zero()
    {
        // 1/3 has no exact decimal, so any drift in the averages would show.
        decimal[] got = Readings(15, [.. Enumerable.Repeat(1m / 3m, 100)]);

        Assert.Equal(85, got.Length);
        Assert.All(got, value => Assert.Equal(0m, value));
    }

    [Fact]
    public void A_fall_to_zero_reads_minus_100_and_then_has_no_reference()
    {
        Trix trix = Feed(1, 8m, 0m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(-100m, trix.Value);

        trix.UpdateRaw(5m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(6m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(20m, trix.Value);
    }

    [Fact]
    public void A_reference_that_is_almost_zero_does_not_stop_the_indicator()
    {
        // From period 4 on, rounding holds the averages at the smallest decimal instead of letting them reach zero. The next
        // real price is then a change of about 1e29 percent, which no decimal can hold.
        Trix trix = new(15);
        trix.UpdateRaw(100m);
        for (int i = 0; i < 1000; i++) { trix.UpdateRaw(0m); }
        Assert.True(trix.IsInitialized);

        trix.UpdateRaw(512m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        // alpha = 1/8: the averages went 64, 8, 1 and now 120, 22, 3.625.
        trix.UpdateRaw(512m);
        Assert.True(trix.IsInitialized);
        Check.Close(262.5m, trix.Value);
    }

    [Fact]
    public void Bars_use_the_close_and_trades_their_price()
    {
        Trix bars = new(1);
        bars.Update(Make.Bar(high: 300m, low: 100m, close: 200m));
        bars.Update(Make.Bar(high: 900m, low: 100m, close: 250m));
        Assert.Equal(25m, bars.Value);

        Trix trades = new(1);
        trades.Update(Make.Trade(200m));
        trades.Update(Make.Trade(250m));
        Assert.Equal(25m, trades.Value);
    }

    [Theory]
    [InlineData(PriceType.Last, 40)] // a quote has no last price, so the middle: 100 to 140
    [InlineData(PriceType.Bid, 25)]
    [InlineData(PriceType.Ask, 50)]
    public void Quotes_use_the_chosen_side(PriceType priceType, int expected)
    {
        Trix trix = new(1, priceType);
        trix.Update(Make.Quote(bid: 80m, ask: 120m));
        trix.Update(Make.Quote(bid: 100m, ask: 180m));

        Assert.Equal(expected, trix.Value);
    }

    [Fact]
    public void Reset_in_the_middle_forgets_all_three_averages()
    {
        decimal[] closes = Series.Closes;
        Trix trix = Feed(4, 900m, 1m, 700m, 2m, 500m, 3m, 300m);

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        Trix fresh = new(4);
        foreach (decimal close in closes)
        {
            trix.UpdateRaw(close);
            fresh.UpdateRaw(close);
            Assert.Equal(fresh.IsInitialized, trix.IsInitialized);
            Assert.Equal(fresh.Value, trix.Value);
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("2.5")]
    [InlineData("two")]
    public void The_factory_refuses_a_period_that_is_not_a_positive_whole_number(string period)
    {
        ArgumentException error = Assert.ThrowsAny<ArgumentException>(() =>
            new BuiltinIndicatorFactory().Create("TRIX", new Dictionary<string, string> { ["period"] = period }));

        Assert.Equal("period", error.ParamName);
    }

    private static Trix Feed(int period, params decimal[] prices)
    {
        Trix trix = new(period);
        foreach (decimal price in prices) { trix.UpdateRaw(price); }
        return trix;
    }

    private static decimal[] Readings(int period, decimal[] prices)
    {
        Trix trix = new(period);
        List<decimal> readings = [];
        foreach (decimal price in prices)
        {
            trix.UpdateRaw(price);
            if (trix.IsInitialized) { readings.Add(trix.Value); }
        }

        return [.. readings];
    }

    /// <summary>How much the third average moves now for a price step of 1 that happened j inputs ago.</summary>
    private static decimal[] Moves(int period)
    {
        // Settled at 1, then 2 for ever. The readings are changes in percent, so they give the third average back.
        decimal level = 1m;
        decimal[] prices = [.. Enumerable.Repeat(1m, period + 1), .. Enumerable.Repeat(2m, 12 * period + 20)];
        return [.. Readings(period, prices).Skip(1).Select(reading =>
        {
            decimal move = level * reading / 100m;
            level += move;
            return move;
        })];
    }

    /// <summary>
    /// The chance, in percent, that TRIX after this many prices has another sign than TRIX with the full history, when
    /// price steps are independent and have no trend. Both are weighted sums of steps and differ only in the steps before
    /// the start, so they correlate by sqrt(seen / all) of the squared weights, and two such sums disagree on the sign
    /// with probability arccos(correlation) / pi.
    /// </summary>
    private static decimal WrongWay(decimal[] moves, int prices)
    {
        decimal seen = moves.Take(prices - 1).Sum(m => m * m) / moves.Sum(m => m * m);
        return (decimal)(100.0 * Math.Acos(Math.Sqrt((double)seen)) / Math.PI);
    }

    private static string Text(decimal value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    private static string Guide()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Bytex.slnx"))) { folder = folder.Parent; }
        return File.ReadAllText(Path.Combine(folder!.FullName, "docs", "concepts", "indicators.md"));
    }
}
