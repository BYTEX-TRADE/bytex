using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = one-bar % change of EMA(EMA(EMA(price))). Each stage is fed only after the
// previous stage is initialized. Expected values below were computed independently
// (plain arithmetic, alpha = 2/(3+1) = 0.5 for period 3), not from the indicator:
//   stage1 from bar 3: 11.75, 11.875, 13.4375, 15.71875, ...
//   stage2 from bar 5: 12.625, 14.171875, 15.265625, ...
//   stage3 from bar 7: 14.33203125, 15.52734375, 17.216796875, ...
//   TRIX bar 8 = (15.52734375-14.33203125)/14.33203125*100 = 8.340147179067865...
public class TrixTests
{
    private static readonly decimal[] Inputs = [10m, 11m, 13m, 12m, 15m, 18m, 17m, 20m, 24m, 23m, 27m, 30m];

    [Fact]
    public void Values_match_independently_computed_table()
    {
        // (index, expected TRIX %) from the hand computation in the header.
        (int Index, decimal Expected)[] table =
        [
            (7, 8.340147179067865m),
            (8, 10.880503144654089m),
            (9, 9.463981849120817m),
            (10, 9.691167707334767m),
            (11, 10.176557425450252m),
        ];
        Trix trix = new(3);

        for (int i = 0; i < Inputs.Length; i++)
        {
            trix.UpdateRaw(Inputs[i]);
            foreach ((int index, decimal expected) in table)
            {
                if (index == i)
                {
                    Check.Close(expected, trix.Value, tolerance: 0.000000000001m, because: $"index {i}");
                }
            }
        }
    }

    [Fact]
    public void Not_initialized_until_bar_3N_minus_1()
    {
        Trix trix = new(3);

        for (int i = 0; i < Inputs.Length; i++)
        {
            trix.UpdateRaw(Inputs[i]);
            Assert.Equal(i >= 7, trix.IsInitialized);
        }
    }

    [Fact]
    public void Constant_series_gives_zero()
    {
        Trix trix = new(4);
        for (int i = 0; i < 20; i++)
        {
            trix.UpdateRaw(42.5m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void Falling_series_gives_negative_value()
    {
        Trix trix = new(3);
        foreach (decimal v in new[] { 30m, 27m, 23m, 24m, 20m, 17m, 18m, 15m, 12m, 13m, 11m, 10m })
        {
            trix.UpdateRaw(v);
        }

        Assert.True(trix.IsInitialized);
        Assert.True(trix.Value < 0m);
    }

    [Fact]
    public void Reset_clears_state()
    {
        Trix trix = new(3);
        foreach (decimal v in Inputs)
        {
            trix.UpdateRaw(v);
        }

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void Period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(0));
    }
}
