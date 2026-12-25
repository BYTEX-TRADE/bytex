using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Tillson T3: six cascaded EMAs combined with the volume-factor coefficients.
// Reference values come from an independent 50-digit decimal calculation of the same recurrence.
public class TillsonT3Tests
{
    private static readonly decimal[] Prices =
    [
        100m, 101.5m, 99.25m, 102m, 103.75m, 101m, 98.5m, 97m, 99m, 104.25m,
        106m, 105.5m, 107.25m, 103m, 102.5m, 108m, 110.75m, 109m, 111.5m, 112m,
        108.25m, 107m, 106.5m, 109.75m, 113m, 114.5m, 112.25m, 110m, 111m, 115.5m,
    ];

    [Fact]
    public void Values_match_the_50_digit_reference_for_the_default_parameters()
    {
        decimal[] want =
        [
            100.000m,
            100.1752757201646090534979423868m,
            100.2071440329218106995884773663m,
            100.4109080932784636488340192044m,
            100.9599109891784788904130467916m,
            101.3685593659503124523700655388m,
            101.2655231417974902199867906315m,
            100.6204064082372267100204914562m,
            99.94498928008941726362851191383m,
            100.0311110433707598773899642670m,
            100.9173134293782794745272235718m,
            102.1382930970282266098734907126m,
            103.5482865248203225513971203521m,
            104.3980974365658807477267935615m,
            104.6204573843073126677097348870m,
            105.0691088026322737928297850040m,
            106.0823719856007236967101482682m,
            107.1798129582041800582209269784m,
            108.4072463638476625156841752201m,
            109.6436304549213710820344955336m,
            110.2863524917916249787990601139m,
            110.2375081722701501345031342094m,
            109.6936359347448475071395252142m,
            109.3183560036267354371179673616m,
            109.5805168181086414527209224103m,
            110.4542402416050609473181321204m,
            111.3297904977831676459738001998m,
            111.7325363225218734413953642289m,
            111.8330918684939853519017435680m,
            112.2953556826158784007618202631m,
        ];

        TillsonT3 t3 = new();
        for (int i = 0; i < Prices.Length; i++)
        {
            t3.UpdateRaw(Prices[i]);
            Check.Close(want[i], t3.Value, 0.000000000000000000000001m, because: $"index {i}");
        }
    }

    [Fact]
    public void A_zero_volume_factor_is_the_triple_exponential_average()
    {
        decimal[] want =
        [
            100m,
            100.0960000m,
            100.12480000m,
            100.248960000m,
            100.5740800000m,
            100.85542400000m,
            100.877532160000m,
            100.5877012480000m,
            100.23089909760000m,
            100.242447974400000m,
        ];

        TillsonT3 t3 = new(4, 0m);
        for (int i = 0; i < want.Length; i++)
        {
            t3.UpdateRaw(Prices[i]);
            Check.Close(want[i], t3.Value, 0.000000000000000000000001m, because: $"index {i}");
        }
    }

    [Fact]
    public void It_is_not_initialized_until_the_period_has_been_seen()
    {
        TillsonT3 t3 = new(5);
        for (int i = 0; i < 4; i++)
        {
            t3.UpdateRaw(Prices[i]);
            Assert.True(t3.HasInputs);
            Assert.False(t3.IsInitialized, $"after {i + 1} inputs");
        }

        t3.UpdateRaw(Prices[4]);
        Assert.True(t3.IsInitialized);
        Assert.Equal(5, t3.Count);
    }

    [Fact]
    public void A_flat_series_stays_at_that_price()
    {
        TillsonT3 t3 = new(5, 0.7m);
        for (int i = 0; i < 20; i++)
        {
            t3.UpdateRaw(42.5m);
            Assert.Equal(42.5m, t3.Value);
        }

        TillsonT3 zeros = new(3);
        for (int i = 0; i < 8; i++)
        {
            zeros.UpdateRaw(0m);
            Assert.Equal(0m, zeros.Value);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TillsonT3(period));
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("1.01")]
    public void A_volume_factor_outside_zero_to_one_is_rejected(string factor)
    {
        decimal volumeFactor = decimal.Parse(factor, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Throws<ArgumentOutOfRangeException>(() => new TillsonT3(5, volumeFactor));
    }

    [Fact]
    public void Reset_replays_the_same_values()
    {
        TillsonT3 t3 = new(5, 0.7m);
        List<decimal> first = [];
        foreach (decimal price in Prices)
        {
            t3.UpdateRaw(price);
            first.Add(t3.Value);
        }

        t3.Reset();
        Assert.False(t3.HasInputs);
        Assert.False(t3.IsInitialized);
        Assert.Equal(0m, t3.Value);
        Assert.Equal(0, t3.Count);

        for (int i = 0; i < Prices.Length; i++)
        {
            t3.UpdateRaw(Prices[i]);
            Assert.Equal(first[i], t3.Value);
        }
    }

    [Fact]
    public void An_overflow_leaves_the_previous_state_unchanged()
    {
        // v = 1 makes c4 = 8, so seeding every EMA with decimal.MaxValue overflows the combination.
        TillsonT3 extreme = new(5, 1m);
        Assert.Throws<OverflowException>(() => extreme.UpdateRaw(decimal.MaxValue));
        Assert.False(extreme.HasInputs);
        Assert.False(extreme.IsInitialized);
        Assert.Equal(0m, extreme.Value);
        Assert.Equal(0, extreme.Count);

        extreme.UpdateRaw(10m);
        Assert.Equal(10m, extreme.Value);
        Assert.Equal(1, extreme.Count);

        TillsonT3 t3 = new(5, 1m);
        foreach (decimal price in Prices.Take(8))
        {
            t3.UpdateRaw(price);
        }

        decimal before = t3.Value;
        int count = t3.Count;
        bool overflowed = false;
        for (int i = 0; i < 40; i++)
        {
            before = t3.Value;
            count = t3.Count;
            try
            {
                t3.UpdateRaw(decimal.MaxValue);
            }
            catch (OverflowException)
            {
                overflowed = true;
                break;
            }
        }

        Assert.True(overflowed, "feeding decimal.MaxValue never overflowed");
        Assert.Equal(before, t3.Value);
        Assert.Equal(count, t3.Count);
        Assert.True(t3.HasInputs);
    }

    [Fact]
    public void The_factory_builds_T3_with_its_volume_factor()
    {
        BuiltinIndicatorFactory factory = new();
        TillsonT3 t3 = Assert.IsType<TillsonT3>(factory.Create("t3", new Dictionary<string, string>
        {
            ["period"] = "8",
            ["volumeFactor"] = "0.5",
        }));
        Assert.Equal(8, t3.Period);
        Assert.Equal(0.5m, t3.VolumeFactor);
        Assert.Equal("T3(8)", t3.Name);
    }
}
