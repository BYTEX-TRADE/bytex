using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class RogersSatchellVolatilityTests
{
    [Fact]
    public void Matches_hand_computed_values_for_single_and_rolling_window()
    {
        // Formula per bar: rs = ln(H/C)*ln(H/O) + ln(L/C)*ln(L/O)
        // Window of period 2:
        //
        // Bar 1: O=100, H=110, L=95, C=105
        //   ln(110/105) * ln(110/100) = 0.04652001563489291 * 0.09531017980432493 = 0.004433831054565896
        //   ln(95/105)  * ln(95/100)  = -0.10008345855698241 * -0.05129329438755058 = 0.005133609866497942
        //   rs1 = 0.009567440921063838
        //   sqrt(rs1) = 0.09781329623861899
        //
        // Bar 2: O=105, H=120, L=100, C=110
        //   ln(120/110) * ln(120/105) = 0.0870113769896297  * 0.13353139262452263 = 0.011618750351624792
        //   ln(100/110) * ln(100/105) = -0.09531017980432493 * -0.04879016416943205 = 0.004650199315236993
        //   rs2 = 0.016268949666861785
        //   mean(rs1, rs2) = 0.012918195293962812
        //   sqrt(mean)     = 0.11365823899728003
        //
        // Bar 3 (evicts Bar 1): O=110, H=110, L=110, C=110 (flat bar -> rs3 = 0)
        //   mean(rs2, rs3) = 0.008134474833430893
        //   sqrt(mean)     = 0.09019132349306612

        RogersSatchellVolatility rs = new(2);
        Assert.False(rs.HasInputs);
        Assert.False(rs.IsInitialized);

        rs.Update(100m, 110m, 95m, 105m);
        Assert.True(rs.HasInputs);
        Assert.False(rs.IsInitialized);
        decimal rs1 = (decimal)(Math.Log(110d / 105d) * Math.Log(110d / 100d) + Math.Log(95d / 105d) * Math.Log(95d / 100d));
        Check.Close(rs1, rs.Variance, 1e-12m);
        Check.Close((decimal)Math.Sqrt((double)rs1), rs.Value, 1e-12m);

        rs.Update(105m, 120m, 100m, 110m);
        Assert.True(rs.IsInitialized);
        decimal rs2 = (decimal)(Math.Log(120d / 110d) * Math.Log(120d / 105d) + Math.Log(100d / 110d) * Math.Log(100d / 105d));
        decimal var12 = (rs1 + rs2) / 2m;
        Check.Close(var12, rs.Variance, 1e-12m);
        Check.Close((decimal)Math.Sqrt((double)var12), rs.Value, 1e-12m);

        rs.Update(110m, 110m, 110m, 110m);
        Assert.True(rs.IsInitialized);
        decimal var23 = rs2 / 2m;
        Check.Close(var23, rs.Variance, 1e-12m);
        Check.Close((decimal)Math.Sqrt((double)var23), rs.Value, 1e-12m);
    }

    [Fact]
    public void Flat_bars_produce_zero_volatility()
    {
        RogersSatchellVolatility rs = new(3);
        for (int i = 0; i < 4; i++)
        {
            rs.Update(250m, 250m, 250m, 250m);
        }

        Assert.True(rs.IsInitialized);
        Assert.Equal(0m, rs.Variance);
        Assert.Equal(0m, rs.Value);
    }

    [Fact]
    public void Reset_clears_state_and_window()
    {
        RogersSatchellVolatility rs = new(2);
        rs.Update(100m, 110m, 95m, 105m);
        rs.Update(105m, 120m, 100m, 110m);
        Assert.True(rs.IsInitialized);

        rs.Reset();
        Assert.False(rs.HasInputs);
        Assert.False(rs.IsInitialized);
        Assert.Equal(0m, rs.Variance);
        Assert.Equal(0m, rs.Value);
    }

    [Fact]
    public void Refuses_invalid_periods_non_positive_prices_and_raw_values()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RogersSatchellVolatility(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RogersSatchellVolatility(-5));

        RogersSatchellVolatility rs = new(2);
        Assert.Throws<ArgumentOutOfRangeException>(() => rs.Update(0m, 10m, 5m, 8m));
        Assert.Throws<ArgumentOutOfRangeException>(() => rs.Update(8m, -10m, 5m, 8m));
        Assert.Throws<ArgumentOutOfRangeException>(() => rs.Update(8m, 10m, 0m, 8m));
        Assert.Throws<ArgumentOutOfRangeException>(() => rs.Update(8m, 10m, 5m, -1m));
        Assert.Throws<NotSupportedException>(() => rs.UpdateRaw(100m));
    }
}
