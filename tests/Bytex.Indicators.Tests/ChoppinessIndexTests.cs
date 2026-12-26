using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// CHOP_N = 100 * log10(sum of the last N true ranges / (highest high - lowest low)) / log10(N), N >= 2.
// The first true range is H - L; later ones are max(H - L, |H - prevClose|, |L - prevClose|).
// Decimal expectations were evaluated outside .NET: exact rationals for the sums and ranges, then 60-digit
// logarithms (Python fractions and decimal), rounded to 24 places.
public class ChoppinessIndexTests
{
    private const decimal Precise = 0.000000000000000000000001m;

    [Fact]
    public void A_market_that_never_steps_back_reads_exactly_zero()
    {
        // TR 1, then max(1, |3 - 2|, |2 - 2|) = 1; range 3 - 1 = 2; log(2 / 2) = 0
        Assert.Equal(0m, Feed(new ChoppinessIndex(2), (2m, 1m, 2m), (3m, 2m, 3m)).Value);

        // The same downhill, over a longer window: ten steps of 1 cover a range of 10.
        ChoppinessIndex falling = new(10);
        for (int i = 0; i < 10; i++)
        {
            falling.Update(Make.Bar(high: 50m - i, low: 49m - i, close: 49m - i));
        }

        Assert.Equal(0m, falling.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(14)]
    [InlineData(100)]
    public void A_market_that_repeats_one_bar_reads_exactly_one_hundred(int period)
    {
        // N true ranges of 2 over a range of 2: log(N) / log(N)
        ChoppinessIndex chop = new(period);
        for (int i = 0; i < period + 5; i++)
        {
            chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        }

        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Half_the_logarithm_is_exactly_the_middle_of_the_scale()
    {
        // N = 4: true ranges 1, 1, 1, 1 over a range of 2; log(2) / log(4) = 1 / 2
        ChoppinessIndex chop = Feed(new ChoppinessIndex(4), (2m, 1m, 2m), (3m, 2m, 2m), (2m, 1m, 2m), (3m, 2m, 3m));

        Assert.Equal(50m, chop.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table_including_gaps_and_evictions()
    {
        // N = 3
        // H   L   C     TR                                 sum   range         CHOP = 100 * log3(sum / range)
        // 10  8   9     2
        // 11  9   10    max(2, |11-9|, |9-9|)      = 2
        // 15  13  14    max(2, |15-10|, |13-10|)   = 5     9     15 - 8  = 7   log3(9/7)
        // 14  12  13    max(2, |14-14|, |12-14|)   = 2     9     15 - 9  = 6   log3(3/2)
        // 9   8   8.5   max(1, |9-13|, |8-13|)     = 5     12    15 - 8  = 7   log3(12/7)
        ChoppinessIndex chop = new(3);
        (decimal High, decimal Low, decimal Close, decimal Expected)[] rows =
        [
            (10m, 8m, 9m, 0m),
            (11m, 9m, 10m, 0m),
            (15m, 13m, 14m, 22.875625083857773993207169m),
            (14m, 12m, 13m, 36.907024642854256290047289m),
            (9m, 8m, 8.5m, 49.061575798149261413112592m),
        ];

        foreach ((decimal high, decimal low, decimal close, decimal expected) in rows)
        {
            chop.Update(Make.Bar(high, low, close));
            Check.Close(expected, chop.Value, Precise);
        }
    }

    [Theory]
    [InlineData(2, """
        20.539935042314267623297091 85.592382232657889891903002 83.346081339706950464553655 63.127769363369654779765179
        58.496250072115618145373894 31.434349965937081994160850 62.868387815047410611588387 65.861954244646511333858992
        24.691474047051687776990234 61.608501821693674530137317 54.619293055658085072049606 55.604980880591736529462382
        81.504931384760481515935101 24.616058726939765082366331 40.944348280562069600232921 66.506103959248244007437271
        74.982774510325570641060936 45.500390659648852150792208 63.451832519538850270552819 9.071356375082709781475479
        12.993030404513406073410472 25.005485967454834761681244 48.393258048991136588941739 47.290399352868459102585078
        37.231662429422199535561624 58.033105198951038075764144 72.412524839278155919996487 61.579990464374915324958634
        49.406574544411439560596426 33.357845462628799517773933 50.467471176352023305533705 36.975661997797746520018753
        36.975661997797746520018753 79.538228039152812436730160 76.867445389354432793293141 19.956449188218648215410050
        82.932961231486577435573498 65.535182861255412247912778 66.448284036468255861057345
        """)]
    [InlineData(5, """
        47.721535748556648842987621 55.765483731222095697514612 53.532094995940762320905181 52.997608129714429056521333
        48.704956425698958183327649 33.526273919332381070871629 42.668082125086200860167138 41.380670005887174820845593
        52.304437982800188093714092 72.303247800049518750200066 44.941169407195066492685997 41.714552046385429358272634
        40.793829389336949529432569 39.277853651467733849046558 40.327859539054877280040176 53.576903712161222603991648
        35.476269635465200863936950 22.718715092805068618343382 18.356424254015440387172982 18.213757091846927497938302
        24.736097660381574068168943 30.645224202512867986342615 38.708853750035515395298652 51.003814438743004649029064
        55.565985441218493776991688 55.169110450400804140582289 47.453494103726474592772331 46.366130217248040368722214
        42.599428320557555050609566 41.473038942803565040398663 59.617055047140833265796814 72.557614471492736617175538
        47.254771158875813817584996 58.583046414813648398052289 56.452546492218088384744693 62.612439646020204880208417
        """)]
    [InlineData(14, """
        43.180557481224829401703217 51.536450072652027583868541 52.188839734743714151746613 53.485437460240258283976433
        54.153275089802821097393834 49.040371403147026346602560 45.324750640116148426401523 38.949391221431573045055854
        32.525421151540738137423123 28.725968731627502367751265 27.754694973778478882026993 25.201436064417915415193295
        24.333631933134773698859326 23.796924065028395545304340 26.278964344392569422506846 30.150348514207785377078965
        32.868320969784692538353066 32.879123738977840943971399 33.926145952097257688791530 33.819538225990858960769040
        38.899667012374730418700689 45.379519691237042163905301 52.871849031137041108471720 56.895394054112557701681821
        56.992979269440488109417452 51.093815712047598490760297 49.988341275308984340429894
        """)]
    public void Values_match_the_sixty_digit_reference_on_the_bar_series(int period, string reference)
    {
        decimal[] want = Series.Parse(reference.ReplaceLineEndings(" "));
        Assert.Equal(Series.Bars.Length - period + 1, want.Length);
        ChoppinessIndex chop = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            int ready = i - period + 1;
            Assert.Equal(ready >= 0, chop.IsInitialized);
            Check.Close(ready >= 0 ? want[ready] : 0m, chop.Value, Precise, $"index {i}");
        }
    }

    [Fact]
    public void Until_the_window_is_full_the_value_stays_zero()
    {
        ChoppinessIndex chop = new(4);
        Assert.False(chop.HasInputs);

        for (int i = 1; i <= 3; i++)
        {
            chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
            Assert.True(chop.HasInputs);
            Assert.False(chop.IsInitialized, $"after {i} bars");
            Assert.Equal(0m, chop.Value);
        }

        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_window_without_range_reads_one_hundred_like_the_narrowest_window_that_has_one()
    {
        ChoppinessIndex narrow = new(5);
        ChoppinessIndex flat = new(5);
        for (int i = 0; i < 12; i++)
        {
            narrow.Update(high: 50.0000000001m, low: 50m, close: 50m);
            flat.Update(high: 50m, low: 50m, close: 50m);
        }

        Assert.Equal(100m, narrow.Value);
        Assert.Equal(100m, flat.Value);
        Assert.True(flat.IsInitialized);

        // Trading resumes one way: the flat bars leave no trace in the arithmetic. TR 0 0 0 0 5 over 5.
        flat.Update(high: 55m, low: 50m, close: 55m);
        Assert.Equal(0m, flat.Value);
    }

    [Fact]
    public void A_gap_into_a_window_without_range_reads_one_hundred()
    {
        // The distance is 90 and the range is 0, so the quotient does not exist.
        ChoppinessIndex chop = Feed(new ChoppinessIndex(2), (100m, 100m, 100m), (10m, 10m, 10m), (10m, 10m, 10m));

        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_gap_into_the_oldest_bar_is_distance_and_can_pass_one_hundred()
    {
        // The close of 100 has left the window, but the first bar in it still travelled from there:
        // TR 91 and 1 over a range of 1, 100 * log2(92). One bar later that gap is gone.
        ChoppinessIndex chop = Feed(new ChoppinessIndex(2), (100m, 100m, 100m), (10m, 9m, 9m), (10m, 9m, 9m));
        Check.Close(652.356195605701287229414824m, chop.Value, Precise);

        chop.Update(Make.Bar(high: 10m, low: 9m, close: 9m));
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Single_prices_are_bars_without_a_height()
    {
        // TR 0, 4, 3, 5 with N = 3: (0 + 4 + 3) / 4, then (4 + 3 + 5) / 5
        ChoppinessIndex raw = new(3);
        ChoppinessIndex trades = new(3);
        ChoppinessIndex quotes = new(3);
        ChoppinessIndex bars = new(3);
        foreach (decimal price in new[] { 100m, 104m, 101m, 106m })
        {
            raw.UpdateRaw(price);
            trades.Update(Make.Trade(price));
            quotes.Update(Make.Quote(bid: price - 1m, ask: price + 1m));
            bars.Update(Make.Bar(price, price, price));
        }

        Check.Close(79.688598642498770700201382m, raw.Value, Precise);
        Assert.Equal(raw.Value, trades.Value);
        Assert.Equal(raw.Value, quotes.Value);
        Assert.Equal(raw.Value, bars.Value);
    }

    [Theory]
    [InlineData("0.00000001")]
    [InlineData("1000")]
    [InlineData("100000000000000000000")]
    public void The_unit_the_price_is_quoted_in_does_not_matter(string unit)
    {
        decimal scale = Series.Parse(unit)[0];
        ChoppinessIndex plain = new(5);
        ChoppinessIndex scaled = new(5);
        foreach (Ohlcv bar in Series.Bars)
        {
            plain.Update(bar.High, bar.Low, bar.Close);
            scaled.Update(bar.High * scale, bar.Low * scale, bar.Close * scale);
            Check.Close(plain.Value, scaled.Value, Precise);
        }
    }

    [Fact]
    public void A_quotient_too_large_for_a_decimal_is_still_measured()
    {
        // A gap of 1e27 into a window 1e-28 high: the quotient is 1e55, and a decimal ends near 7.9e28.
        const decimal Tick = 0.0000000000000000000000000001m;
        ChoppinessIndex chop = Feed(new ChoppinessIndex(2), (1e27m, 1e27m, 1e27m));
        chop.Update(high: Tick, low: 0m, close: 0m);
        chop.Update(high: Tick, low: 0m, close: 0m);

        // 100 * log2(1e55)
        Check.Close(18270.604521880492913286756862m, chop.Value, 0.00000000000000000000001m);
    }

    [Fact]
    public void A_refused_bar_changes_nothing()
    {
        ChoppinessIndex chop = Feed(new ChoppinessIndex(2), (6e28m, 6e28m, 6e28m));
        Assert.Throws<ArgumentOutOfRangeException>(() => chop.Update(high: 1m, low: 2m, close: 1m));
        Assert.Throws<OverflowException>(() => chop.Update(high: 6e28m, low: -6e28m, close: 0m));
        Assert.False(chop.IsInitialized);

        // The previous close is still 6e28: TR 0 and 1e28 over a range of 1e28.
        chop.Update(high: 7e28m, low: 7e28m, close: 7e28m);
        Assert.Equal(0m, chop.Value);

        // Here the true range itself fits and only the distance over the window does not.
        ChoppinessIndex far = Feed(new ChoppinessIndex(2), (5e28m, 0m, 0m), (1m, 0m, 0m));
        decimal before = far.Value;
        far.Update(high: 5e28m, low: 0m, close: 0m);
        Assert.Throws<OverflowException>(() => far.Update(high: 5e28m, low: 0m, close: 5e28m));
        Assert.Equal(before, far.Value);
        far.Update(high: 1m, low: 0m, close: 1m);
        Assert.Equal(before, far.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period)).ParamName);
    }

    [Fact]
    public void The_factory_passes_the_period_and_reports_a_bad_one()
    {
        BuiltinIndicatorFactory factory = new();
        IIndicator chop = factory.Create("chop", new Dictionary<string, string> { ["period"] = "9" });

        Assert.Equal(9, Assert.IsType<ChoppinessIndex>(chop).Period);
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("CHOP", new Dictionary<string, string> { ["period"] = "1" }));
    }

    [Fact]
    public void Reset_forgets_the_window_and_the_previous_close()
    {
        ChoppinessIndex chop = Feed(new ChoppinessIndex(2), (1001m, 999m, 1000m), (1001m, 999m, 1000m));

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // With the old close still in memory the first true range would be 999 rather than 1.
        Feed(chop, (2m, 1m, 2m), (3m, 2m, 3m));
        Assert.Equal(0m, chop.Value);
    }

    private static ChoppinessIndex Feed(ChoppinessIndex chop, params (decimal High, decimal Low, decimal Close)[] bars)
    {
        foreach ((decimal high, decimal low, decimal close) in bars)
        {
            chop.Update(high, low, close);
        }

        return chop;
    }
}
