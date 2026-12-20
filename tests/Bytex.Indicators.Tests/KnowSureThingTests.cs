using Bytex.Core.Model;

namespace Bytex.Indicators.Tests;

public class KnowSureThingTests
{
    [Fact]
    public void Matches_exact_weighted_smoothed_roc_and_signal()
    {
        // Compact periods: roc=(1,2,3,4), sma=(2,2,2,2), signal=2
        // Warmup: max(roc_i + sma_i) = 4 + 2 = 6 bars for KST Value, +1 bar for signal(2) => initialized on bar 7 (index 6).
        KnowSureThing kst = new(1, 2, 3, 4, 2, 2, 2, 2, 2);

        RateOfChange r1 = new(1), r2 = new(2), r3 = new(3), r4 = new(4);
        SimpleMovingAverage s1 = new(2), s2 = new(2), s3 = new(2), s4 = new(2), sig = new(2);

        decimal[] prices = [100m, 102m, 105m, 103m, 108m, 112m, 115m, 111m, 120m];
        for (int i = 0; i < prices.Length; i++)
        {
            decimal p = prices[i];
            kst.UpdateRaw(p);
            r1.UpdateRaw(p); r2.UpdateRaw(p); r3.UpdateRaw(p); r4.UpdateRaw(p);
            if (r1.IsInitialized) s1.UpdateRaw(r1.Value);
            if (r2.IsInitialized) s2.UpdateRaw(r2.Value);
            if (r3.IsInitialized) s3.UpdateRaw(r3.Value);
            if (r4.IsInitialized) s4.UpdateRaw(r4.Value);

            if (s1.IsInitialized && s2.IsInitialized && s3.IsInitialized && s4.IsInitialized)
            {
                decimal expected = s1.Value + (2m * s2.Value) + (3m * s3.Value) + (4m * s4.Value);
                sig.UpdateRaw(expected);
                Assert.Equal(expected, kst.Value, 12);
                Assert.Equal(sig.Value, kst.Signal, 12);
                Assert.Equal(expected - sig.Value, kst.Histogram, 12);
                Assert.Equal(sig.IsInitialized, kst.IsInitialized);
            }
            else
            {
                Assert.False(kst.IsInitialized);
            }
        }

        Assert.True(kst.IsInitialized);
    }

    [Fact]
    public void Constant_price_produces_zero_kst_and_signal()
    {
        KnowSureThing kst = new(1, 2, 3, 4, 2, 2, 2, 2, 2);
        for (int i = 0; i < 10; i++)
        {
            kst.UpdateRaw(250m);
        }

        Assert.True(kst.IsInitialized);
        Assert.Equal(0m, kst.Value);
        Assert.Equal(0m, kst.Signal);
        Assert.Equal(0m, kst.Histogram);
    }

    [Fact]
    public void Reset_clears_state_and_reproduces_identical_output()
    {
        KnowSureThing kst = new(1, 2, 3, 4, 2, 2, 2, 2, 2);
        decimal[] prices = [100m, 102m, 105m, 103m, 108m, 112m, 115m, 111m];

        foreach (decimal p in prices) kst.UpdateRaw(p);
        decimal v = kst.Value, s = kst.Signal, h = kst.Histogram;

        kst.Reset();
        Assert.False(kst.HasInputs);
        Assert.False(kst.IsInitialized);
        Assert.Equal(0m, kst.Value);
        Assert.Equal(0m, kst.Signal);

        foreach (decimal p in prices) kst.UpdateRaw(p);
        Assert.Equal(v, kst.Value);
        Assert.Equal(s, kst.Signal);
        Assert.Equal(h, kst.Histogram);
    }

    [Fact]
    public void Rejects_non_positive_periods()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KnowSureThing(roc1: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KnowSureThing(sma4: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KnowSureThing(signalPeriod: 0));
    }

    [Fact]
    public void Factory_creates_kst_with_custom_parameters_and_price_type()
    {
        BuiltinIndicatorFactory factory = new();
        KnowSureThing kst = Assert.IsType<KnowSureThing>(
            factory.Create("KST", new Dictionary<string, string>
            {
                ["roc1"] = "5",
                ["roc2"] = "10",
                ["roc3"] = "15",
                ["roc4"] = "20",
                ["sma1"] = "5",
                ["sma2"] = "5",
                ["sma3"] = "5",
                ["sma4"] = "10",
                ["signal"] = "6",
                ["priceType"] = "Ask",
            }));

        Assert.Equal("KST(5,10,15,20,5,5,5,10,6)", kst.Name);
        Assert.Equal(PriceType.Ask, kst.PriceType);
    }
}
