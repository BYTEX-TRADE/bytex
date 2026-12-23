using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

// level.channel fits a regression line and a residual standard deviation. Squared
// residuals in raw decimal units underflow for tiny prices and overflow for large ones.
public class ChannelNodeTests
{
    private static IReadOnlyDictionary<string, object?> Feed(NodeHarness h, decimal[] closes, byte precision)
    {
        INodeEvaluator node = h.Create("level.channel", new { lookback = closes.Length, k = 2m });
        IBarObserver observer = (IBarObserver)node;
        CandleSeries series = Fixtures.MinuteBars(h.Market);
        IReadOnlyDictionary<string, object?>? last = null;
        for (int i = 0; i < closes.Length; i++)
        {
            UnixNanos ts = UnixNanos.FromSeconds(1_700_000_000L + i * 60L);
            Price p = new(closes[i], precision);
            Bar bar = new(series, p, p, p, p, new Quantity(1m, 0), ts, ts);
            observer.OnBar(bar);
            last = h.Eval(node, i, bar: bar);
        }

        return last!;
    }

    // Closes 1e-15, 2e-15, 2e-15, 1e-15: the mean is 1.5e-15 and each deviation is 5e-16,
    // so the residual standard deviation is exactly 5e-16 and the k = 2 band is +/- 1e-15.
    [Fact]
    public void Tiny_prices_keep_a_channel_of_nonzero_width()
    {
        using NodeHarness h = new();
        IReadOnlyDictionary<string, object?> result = Feed(h, [1e-15m, 2e-15m, 2e-15m, 1e-15m], 18);

        Assert.Equal(1.5e-15m, (decimal)result["mid"]!);
        Assert.Equal(1e-15m, (decimal)result["upper"]! - (decimal)result["mid"]!);
        Assert.Equal(2.5e-15m, (decimal)result["upper"]!);
        Assert.Equal(5e-16m, (decimal)result["lower"]!);
    }

    // The same shape scaled to 1e15: the deviations are 5e14, whose squares (2.5e29)
    // exceed decimal.MaxValue even though the standard deviation (5e14) is representable.
    [Fact]
    public void Large_prices_do_not_overflow_the_squared_residuals()
    {
        using NodeHarness h = new();
        IReadOnlyDictionary<string, object?> result = Feed(h, [1e15m, 2e15m, 2e15m, 1e15m], 0);

        Assert.Equal(1.5e15m, (decimal)result["mid"]!);
        Assert.Equal(2.5e15m, (decimal)result["upper"]!);
        Assert.Equal(5e14m, (decimal)result["lower"]!);
    }

    // Ordinary prices must keep the same answers the direct formula gave: mean 100.5,
    // deviations +/-0.5, standard deviation 0.5.
    [Fact]
    public void Ordinary_prices_keep_their_channel()
    {
        using NodeHarness h = new();
        IReadOnlyDictionary<string, object?> result = Feed(h, [100m, 101m, 101m, 100m], 2);

        Assert.Equal(100.5m, (decimal)result["mid"]!);
        Assert.Equal(101.5m, (decimal)result["upper"]!);
        Assert.Equal(99.5m, (decimal)result["lower"]!);
        Assert.Equal(0m, (decimal)result["slope"]!);
    }

    // Closes 1, 0, 1, 4: the least-squares line is y = i, so the slope is 1, the fitted value at
    // the newest point is 3, and the residuals 1, -1, -1, 1 give a standard deviation of 1.
    [Fact]
    public void Nonzero_slope_keeps_the_fitted_line()
    {
        using NodeHarness h = new();
        IReadOnlyDictionary<string, object?> result = Feed(h, [1m, 0m, 1m, 4m], 0);

        Assert.Equal(3m, (decimal)result["mid"]!);
        Assert.Equal(1m, (decimal)result["slope"]!);
        Assert.Equal(5m, (decimal)result["upper"]!);
        Assert.Equal(1m, (decimal)result["lower"]!);
    }

    // A constant window has no range and no residual, so the standard deviation is 0 and the
    // band is a point - the scale == 0 path must not divide by zero.
    [Fact]
    public void A_constant_window_has_zero_width()
    {
        using NodeHarness h = new();
        IReadOnlyDictionary<string, object?> result = Feed(h, [100m, 100m, 100m, 100m], 0);

        Assert.Equal(100m, (decimal)result["mid"]!);
        Assert.Equal(100m, (decimal)result["upper"]!);
        Assert.Equal(100m, (decimal)result["lower"]!);
        Assert.Equal(0m, (decimal)result["slope"]!);
    }

    // The window spans 1e15 but the points are almost collinear: the residuals are exactly
    // 0.1, -0.3, 0.3, -0.1, so the standard deviation is 0.3 * sqrt(5) / 3 = sqrt(5) / 10 and
    // the half-width is sqrt(5) / 5 = 0.4472135955... Measured in units of the range the
    // residuals are ~3e-16 and their squares underflow to 0; measured in units of the largest
    // residual they are +/-1/3 and +/-1, so the band keeps its width.
    [Fact]
    public void A_huge_range_with_tiny_residuals_keeps_a_channel_of_nonzero_width()
    {
        using NodeHarness h = new();
        IReadOnlyDictionary<string, object?> result = Feed(h, [0m, 333333333333333m, 666666666666667m, 1000000000000000m], 0);

        Assert.Equal(1000000000000000.1m, (decimal)result["mid"]!);
        decimal halfWidth = (decimal)result["upper"]! - (decimal)result["mid"]!;
        Assert.True(halfWidth > 0m, "the band must not collapse when the range dwarfs the residuals");
        Assert.Equal(0.44721m, halfWidth, 5);
    }
}
