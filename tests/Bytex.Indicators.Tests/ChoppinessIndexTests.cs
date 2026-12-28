using Bytex.Core.Model.Primitives;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// CHOP = 100 * log10(sum(TR) / (highest high - lowest low)) / log10(N), both over the last N bars. TR reaches back to
// the close before each bar; the first bar ever seen has none, so its TR is high - low.
public class ChoppinessIndexTests
{
    [Fact]
    public void Two_bars_that_only_cover_new_ground_give_zero()
    {
        // TR 1 + 1 over a range of 3 - 1 = 2: the ratio is 1 and its logarithm 0.
        Assert.Equal(0m, Run(2, (2m, 1m, 2m), (3m, 2m, 3m)).Value);
    }

    [Fact]
    public void Bars_that_repeat_the_same_range_give_exactly_100()
    {
        // TR 2 + 2 over a range of 2: the ratio is the period itself.
        Assert.Equal(100m, Run(2, (2m, 0m, 1m), (2m, 0m, 1m)).Value);
        Assert.Equal(100m, Run(14, Enumerable.Repeat((2m, 0m, 1m), 14).ToArray()).Value);
    }

    [Fact]
    public void A_gap_into_the_window_is_not_capped_at_100()
    {
        // The close of 13 has left the window but is still the first bar's reference: TR 3 + 1 over 11 - 10 = 1.
        // log(4) / log(2) = 2.
        ChoppinessIndex chop = Run(2, (13m, 13m, 13m), (11m, 10m, 10m), (11m, 10m, 10m));

        Assert.Equal(200m, chop.Value);

        // One bar later the gap is gone from the sum as well.
        chop.Update(11m, 10m, 10m);
        Assert.Equal(100m, chop.Value);
    }

    // Computed outside .NET from the published formula with 60-digit arithmetic (Python's decimal module), on the
    // same forty bars. The same numbers from the pandas-ta-classic library agree to the 12th decimal, which is as far
    // as its double arithmetic goes.
    [Theory]
    [InlineData(5,
        "47.7215357485566488429876 55.7654837312220956975146 53.5320949959407623209052 52.9976081297144290565213 " +
        "48.7049564256989581833276 33.5262739193323810708716 42.6680821250862008601671 41.3806700058871748208456 " +
        "52.3044379828001880937141 72.3032478000495187502001 44.9411694071950664926860 41.7145520463854293582726 " +
        "40.7938293893369495294326 39.2778536514677338490466 40.3278595390548772800402 53.5769037121612226039916 " +
        "35.4762696354652008639369 22.7187150928050686183434 18.3564242540154403871730 18.2137570918469274979383 " +
        "24.7360976603815740681689 30.6452242025128679863426 38.7088537500355153952987 51.0038144387430046490291 " +
        "55.5659854412184937769917 55.1691104504008041405823 47.4534941037264745927723 46.3661302172480403687222 " +
        "42.5994283205575550506096 41.4730389428035650403987 59.6170550471408332657968 72.5576144714927366171755 " +
        "47.2547711588758138175850 58.5830464148136483980523 56.4525464922180883847447 62.6124396460202048802084")]
    [InlineData(14,
        "43.1805574812248294017032 51.5364500726520275838685 52.1888397347437141517466 53.4854374602402582839764 " +
        "54.1532750898028210973938 49.0403714031470263466026 45.3247506401161484264015 38.9493912214315730450559 " +
        "32.5254211515407381374231 28.7259687316275023677513 27.7546949737784788820270 25.2014360644179154151933 " +
        "24.3336319331347736988593 23.7969240650283955453043 26.2789643443925694225068 30.1503485142077853770790 " +
        "32.8683209697846925383531 32.8791237389778409439714 33.9261459520972576887915 33.8195382259908589607690 " +
        "38.8996670123747304187007 45.3795196912370421639053 52.8718490311370411084717 56.8953940541125577016818 " +
        "56.9929792694404881094175 51.0938157120475984907603 49.9883412753089843404299")]
    public void Every_value_matches_an_independent_high_precision_calculation(int period, string expected)
    {
        decimal[] want = Series.Parse(expected);
        ChoppinessIndex chop = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            if (i < period - 1)
            {
                Assert.False(chop.IsInitialized, $"after {i + 1} bars");
                Assert.Equal(0m, chop.Value);
                continue;
            }

            Assert.True(chop.IsInitialized, $"after {i + 1} bars");
            Check.Close(want[i - period + 1], chop.Value, because: $"index {i}");
        }

        Assert.Equal(Series.Bars.Length - period + 1, want.Length);
    }

    [Theory]
    [InlineData("0.00000001", "0")]
    [InlineData("1000000", "0")]
    [InlineData("1", "5000")]
    public void Neither_the_price_unit_nor_its_level_changes_the_value(string scale, string offset)
    {
        decimal factor = Series.Parse(scale)[0];
        decimal shift = Series.Parse(offset)[0];
        ChoppinessIndex plain = new(5);
        ChoppinessIndex moved = new(5);

        foreach (Ohlcv bar in Series.Bars)
        {
            plain.Update(bar.High, bar.Low, bar.Close);
            moved.Update(bar.High * factor + shift, bar.Low * factor + shift, bar.Close * factor + shift);
            Check.Close(plain.Value, moved.Value);
        }
    }

    [Fact]
    public void A_market_that_never_moved_has_no_value_until_it_does()
    {
        ChoppinessIndex chop = Run(3, (5m, 5m, 5m), (5m, 5m, 5m), (5m, 5m, 5m), (5m, 5m, 5m));

        Assert.True(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // TR 0 + 0 + 1 over a range of 1.
        chop.Update(6m, 5m, 6m);
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void A_window_that_turns_flat_after_movement_drops_its_old_value_and_recovers()
    {
        ChoppinessIndex chop = Run(2, (2m, 0m, 1m), (2m, 0m, 1m));
        Assert.Equal(100m, chop.Value);

        // Both highs and lows are now 9 while the jump from 1 is still in the sum: 8 / 0.
        chop.Update(9m, 9m, 9m);
        chop.Update(9m, 9m, 9m);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // The flat bar and one of 9..11 from a close of 9: TR 0 + 2 over 2, then 2 + 2 over 2.
        chop.Update(11m, 9m, 10m);
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
        chop.Update(11m, 9m, 10m);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Quotes_and_trades_count_as_bars_without_a_range_of_their_own()
    {
        // 10, 12, 10: TR 0 + 2 + 2 over a range of 2, so log(2) / log(3).
        const decimal Expected = 63.0929753571457437099527m;
        ChoppinessIndex trades = new(3);
        ChoppinessIndex quotes = new(3);
        foreach (decimal price in new[] { 10m, 12m, 10m })
        {
            trades.Update(Make.Trade(price));
            quotes.Update(Make.Quote(bid: price - 1m, ask: price + 1m));
        }

        Check.Close(Expected, trades.Value);
        Check.Close(Expected, quotes.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected_by_name(int period)
    {
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period)).ParamName);
    }

    [Fact]
    public void Reset_forgets_the_window_and_the_previous_close()
    {
        ChoppinessIndex chop = Run(2, (900m, 800m, 850m), (950m, 700m, 710m));

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // A leftover close of 710 would put about 700 into the first true range.
        chop.Update(2m, 1m, 2m);
        chop.Update(3m, 2m, 3m);
        Assert.Equal(0m, chop.Value);
        Assert.True(chop.IsInitialized);
    }

    private static ChoppinessIndex Run(int period, params (decimal High, decimal Low, decimal Close)[] bars)
    {
        ChoppinessIndex chop = new(period);
        foreach ((decimal high, decimal low, decimal close) in bars)
        {
            chop.Update(Make.Bar(high, low, close));
        }

        return chop;
    }
}
