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
}
