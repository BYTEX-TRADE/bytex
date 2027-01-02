using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class ChoppinessIndexTests
{
    private const decimal OracleTolerance = 1e-22m;

    [Fact]
    public void Starter_examples_produce_exactly_zero_and_one_hundred()
    {
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.True(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Reset();
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_gap_from_the_close_just_outside_the_window_can_exceed_one_hundred()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 1m, low: 0m, close: 0m));
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 2m));
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 2m));

        // The retained true ranges are 3 and 1; the high-low span is 1.
        Check.Close(200m, chop.Value, OracleTolerance);
    }

    [Fact]
    public void A_flat_window_is_initialized_and_reports_zero_even_with_an_entering_gap()
    {
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(12m);
        chop.UpdateRaw(8m);
        chop.UpdateRaw(8m);

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void A_mixed_stream_matches_the_oracle_across_equal_extrema_eviction_and_late_fallback()
    {
        // Independent fixture: Python Decimal at 95 digits, rescanning each window with the
        // predecessor close for each true range, then log10(sum / span) * 100 / log10(3).
        (decimal High, decimal Low, decimal Close, decimal Expected)[] rows =
        [
            (11m, 4m, 7m, 0m),
            (11m, 4m, 8m, 0m),
            (10m, 6m, 9m, 85.96860044100351770315988073m),
            (9m, 7m, 8m, 56.34737703113704333116741002m),
            (8m, 8m, 8m, 36.90702464285425629004728857m),
            (10m, 6m, 9m, 36.90702464285425629004728857m),
            (11m, 4m, 7m, 41.14145894827158209810521076m),
            (11m, 4m, 8m, 85.96860044100351770315988073m),
            (8.0000001m, 8.0000001m, 8.0000001m, 63.09297600731661754994058878m),
            (10m, 6m, 9m, 41.14145977576178436118374583m),
            (9m, 7m, 8m, 36.90702615991962135923160413m),
            (9m, 7m, 8m, 63.09297535714574370995271143m),
            (8m, 8m, 8m, 63.09297535714574370995271143m),
            (8m, 8m, 8m, 0m),
            (8m, 8m, 8m, 0m),
            (12m, 10m, 11m, 0m),
            (12m, 10m, 11m, 36.90702464285425629004728857m),
            (12m, 10m, 11m, 126.1859507142914874199054229m),
            (11m, 9m, 10m, 63.09297535714574370995271143m),
            (8m, 8m, 8m, 36.90702464285425629004728857m),
        ];
        ChoppinessIndex chop = new(3);
        for (int pass = 0; pass < 2; pass++)
        {
            Assert.False(chop.HasInputs);
            Assert.False(chop.IsInitialized);
            Assert.Equal(0m, chop.Value);
            for (int i = 0; i < rows.Length; i++)
            {
                (decimal high, decimal low, decimal close, decimal expected) = rows[i];
                if (high == low)
                {
                    chop.UpdateRaw(close);
                }
                else
                {
                    chop.Update(Make.Bar(high, low, close));
                }

                Assert.True(chop.HasInputs);
                Assert.Equal(i + 1 >= chop.Period, chop.IsInitialized);
                Check.Close(expected, chop.Value, OracleTolerance, $"pass {pass}, row {i}");
            }
            chop.Reset();
        }
    }

    [Fact]
    public void Default_period_preserves_prices_with_more_than_six_fractional_digits()
    {
        ChoppinessIndex chop = new();
        for (int i = 0; i < 13; i++)
        {
            chop.Update(12.000000013m, 10.000000011m, 11.000000012m);
            Assert.False(chop.IsInitialized);
        }

        chop.Update(12.000000014m, 9.999999999m, 11.000000010m);

        Assert.Equal(14, chop.Period);
        Assert.True(chop.IsInitialized);
        // Python Decimal oracle, numerator 13 * 2.000000002 + 2.000000015, span 2.000000015.
        Check.Close(99.99999977129279493366354986m, chop.Value, OracleTolerance);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reset_forgets_a_far_away_close_on_either_path(bool offGrid)
    {
        ChoppinessIndex chop = new(2);
        decimal far = offGrid ? 1000.0000001m : 1000m;
        chop.Update(far + 1m, far - 1m, far);
        chop.UpdateRaw(far);

        chop.Reset();
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Invalid_bars_are_rejected_without_consuming_an_input_or_changing_the_close()
    {
        ChoppinessIndex chop = new(2);
        Assert.ThrowsAny<ArgumentException>(() => chop.Update(1m, 2m, 1m));
        Assert.False(chop.HasInputs);

        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.ThrowsAny<ArgumentException>(() => chop.Update(8.0000001m, 9m, 8m));
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void A_rejected_bar_preserves_the_initialized_decimal_window()
    {
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(10.0000001m);
        chop.Update(12.0000001m, 8.0000001m, 10.0000001m);
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        Assert.ThrowsAny<ArgumentException>(() => chop.Update(99m, 100m, 100m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // Retaining the previous close gives two ranges of four and a span of four.
        chop.Update(12.0000001m, 8.0000001m, 10.0000001m);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Decimal_fallback_handles_a_span_and_true_range_sum_wider_than_decimal()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(decimal.MaxValue, decimal.MinValue, 0m);
        chop.Update(decimal.MaxValue, decimal.MinValue, 0m);

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Decimal_fallback_keeps_a_small_range_after_the_largest_value_leaves()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(decimal.MaxValue, 0m, 0m);
        chop.Update(4e-28m, 0m, 2e-28m);
        chop.Update(4e-28m, 0m, 2e-28m);

        // The retained ranges are both 4e-28, even though one was added alongside decimal.MaxValue.
        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Decimal_fallback_can_take_the_logarithm_of_an_unrepresentably_large_ratio()
    {
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(decimal.MaxValue);
        chop.Update(1e-28m, 0m, 1e-28m);
        chop.Update(1e-28m, 0m, 1e-28m);

        // Python Decimal oracle with numerator decimal.MaxValue + 1e-28 and span 1e-28.
        Assert.True(chop.IsInitialized);
        Check.Close(18901.398665684614574036894403m, chop.Value, OracleTolerance);
    }
}
