using System.Globalization;
using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class TrixTests
{
    [Fact]
    public void Period_three_matches_the_hand_computed_value()
    {
        // alpha = 2 / (3 + 1) = 1/2. After constant 8s, the input 16 gives:
        // EMA1 = 12, EMA2 = 10, EMA3 = 9, and 100 * (9 - 8) / 8 = 12.5.
        Trix trix = new(3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        Assert.Equal(0m, trix.Value);
        trix.UpdateRaw(16m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);

        // Next input 16: EMA1 = 14, EMA2 = 12, EMA3 = 10.5; 100 * (10.5 - 9) / 9 = 50/3.
        trix.UpdateRaw(16m);
        Check.Close(50m / 3m, trix.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(15)]
    public void First_value_is_on_input_period_plus_one(int period)
    {
        Trix trix = new(period);
        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);

        for (int i = 1; i <= period; i++)
        {
            trix.UpdateRaw(20m + i);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized);
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(40m);
        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void Period_one_is_the_raw_percentage_change_and_can_fall()
    {
        Trix trix = new(1);
        decimal[] inputs = [100m, 150m, 75m, 75m, 0m];
        decimal[] expected = [0m, 50m, -50m, 0m, -100m];
        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            Assert.Equal(expected[i], trix.Value);
        }
    }

    [Fact]
    public void Changing_series_matches_an_independent_weighted_sum()
    {
        // Closed form: EMA after n steps is the weighted sum of every input,
        // alpha * (1 - alpha)^age, with the remaining weight on the first input.
        decimal[] inputs = [8m, 10m, 6m, 12m, 16m, 14m, 7m, 9m, 11m, 5m, 18m, 3m];
        const int period = 5;
        decimal[] first = Smooth(inputs, period);
        decimal[] second = Smooth(first, period);
        decimal[] third = Smooth(second, period);
        Trix trix = new(period);

        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            Assert.Equal(i >= period, trix.IsInitialized);
            if (i >= period)
            {
                Check.Close(100m * (third[i] / third[i - 1] - 1m), trix.Value, because: $"input #{i + 1}");
            }
        }
    }

    [Fact]
    public void Zero_previous_value_is_unavailable_until_the_base_is_nonzero()
    {
        Trix trix = new(1);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(0m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(10m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(12m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(20m, trix.Value);

        trix.UpdateRaw(0m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(-100m, trix.Value);

        trix.UpdateRaw(4m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void Negative_values_use_the_signed_denominator()
    {
        Trix trix = new(1);
        trix.UpdateRaw(-100m);
        trix.UpdateRaw(-50m);

        // 100 * (-50 - (-100)) / -100 = -50
        Assert.Equal(-50m, trix.Value);
    }

    [Fact]
    public void Unrepresentable_result_throws_and_keeps_the_previous_state()
    {
        Trix trix = new(1);
        trix.UpdateRaw(0.0000000000000000000000000001m);
        trix.UpdateRaw(0.0000000000000000000000000001m);

        Assert.Throws<OverflowException>(() => trix.UpdateRaw(decimal.MaxValue));
        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(0.0000000000000000000000000002m);
        Assert.Equal(100m, trix.Value);
    }

    [Fact]
    public void Opposite_extremes_can_be_compared_when_the_ratio_fits()
    {
        Trix trix = new(1);
        trix.UpdateRaw(decimal.MaxValue);
        trix.UpdateRaw(-decimal.MaxValue);
        Assert.Equal(-200m, trix.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Period_below_one_is_rejected(int period)
    {
        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(period));
        Assert.Equal("period", e.ParamName);
    }

    [Fact]
    public void Factory_creates_default_and_configured_instances()
    {
        BuiltinIndicatorFactory factory = new();
        Trix defaults = Assert.IsType<Trix>(factory.Create("TRIX", new Dictionary<string, string>()));
        Assert.Equal("TRIX(15)", defaults.Name);
        Assert.Equal(15, defaults.Period);

        Trix custom = Assert.IsType<Trix>(factory.Create("trix", new Dictionary<string, string>
        {
            ["period"] = "1",
            ["priceType"] = "Ask",
        }));
        Assert.Equal(PriceType.Ask, custom.PriceType);
        custom.Update(Make.Quote(bid: 90m, ask: 100m));
        custom.Update(Make.Quote(bid: 95m, ask: 110m));
        Assert.Equal(10m, custom.Value);

        Assert.Throws<ArgumentException>(() => factory.Create("TRIX", new Dictionary<string, string> { ["period"] = "x" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("TRIX", new Dictionary<string, string> { ["period"] = "0" }));
    }

    [Fact]
    public void Bars_use_the_close_and_trades_use_their_price()
    {
        Trix trix = new(1);
        trix.Update(Make.Bar(high: 120m, low: 80m, close: 100m));
        trix.Update(Make.Trade(price: 125m));
        Assert.Equal(25m, trix.Value);
    }

    [Fact]
    public void Reset_restores_the_initial_state()
    {
        Trix trix = new(1);
        trix.UpdateRaw(10m);
        trix.UpdateRaw(20m);

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        trix.UpdateRaw(50m);
        Assert.False(trix.IsInitialized);
        trix.UpdateRaw(40m);
        Assert.Equal(-20m, trix.Value);
    }

    [Fact]
    public void Name_uses_invariant_digits()
    {
        CultureInfo saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo hostile = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            hostile.NumberFormat.NegativeSign = "~";
            CultureInfo.CurrentCulture = hostile;
            Assert.Equal("TRIX(15)", new Trix().Name);
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    private static decimal[] Smooth(decimal[] input, int period)
    {
        decimal alpha = 2m / (period + 1m);
        decimal beta = 1m - alpha;
        decimal[] output = new decimal[input.Length];
        for (int i = 0; i < input.Length; i++)
        {
            decimal sum = 0m;
            decimal weight = alpha;
            for (int j = i; j >= 1; j--)
            {
                sum += weight * input[j];
                weight *= beta;
            }

            decimal seed = 1m;
            for (int j = 0; j < i; j++)
            {
                seed *= beta;
            }

            output[i] = sum + seed * input[0];
        }

        return output;
    }
}
