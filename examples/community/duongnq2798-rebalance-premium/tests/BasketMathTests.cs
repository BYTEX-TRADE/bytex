using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using RebalancePremium.Tool;

namespace RebalancePremium.Tests;

public sealed class BasketMathTests
{
    [Fact]
    public void Volatility_is_the_annualised_sample_deviation()
    {
        double[] returns = BasketMath.Returns([100m, 110m, 99m, 108.9m]);

        Assert.Equal([0.1, -0.1, 0.1], returns, (a, b) => Math.Abs(a - b) < 1e-12);

        // Mean 1/30, squared deviations 0.0044 + 0.0178 + 0.0044, over two, times 365.
        Assert.Equal(Math.Sqrt(0.08 / 3d / 2d * 365d), BasketMath.Volatility(returns), 10);
    }

    [Fact]
    public void Basket_volatility_counts_correlation()
    {
        double[] a = [0.1, -0.1, 0.05, -0.05];
        double[] opposite = [.. a.Select(r => -r)];

        Assert.Equal(BasketMath.Volatility(a), BasketMath.BasketVolatility([0.5, 0.5], [a, a]), 10);
        Assert.Equal(0d, BasketMath.BasketVolatility([0.5, 0.5], [a, opposite]), 10);
    }

    [Fact]
    public void Calm_coins_get_more_and_the_weights_sum_to_one()
    {
        double[] weights = BasketMath.InverseVolatilityWeights([0.5, 1d, 1d], cap: 1d);

        Assert.Equal([0.5, 0.25, 0.25], weights, (a, b) => Math.Abs(a - b) < 1e-12);
    }

    [Fact]
    public void What_a_capped_coin_gives_up_goes_to_the_others_until_they_are_capped_too()
    {
        // Uncapped 4/7, 2/7, 1/7. The first is cut to 0.4 and the second would then take exactly 0.4.
        Assert.Equal([0.4, 0.4, 0.2], BasketMath.InverseVolatilityWeights([0.25, 0.5, 1d], cap: 0.4), (a, b) => Math.Abs(a - b) < 1e-12);

        // Nobody is left to take the rest: it stays in cash.
        Assert.Equal(0.6, BasketMath.InverseVolatilityWeights([0.2, 0.5, 0.9], cap: 0.2).Sum(), 10);
    }

    [Fact]
    public void Median_of_an_even_count_is_the_middle_of_the_two()
    {
        Assert.Equal(2m, BasketMath.Median([9m, 1m, 2m]));
        Assert.Equal(1.5m, BasketMath.Median([9m, 1m, 2m, 0m]));
    }

    [Fact]
    public void Brake_needs_both_the_drawdown_and_the_downtrend()
    {
        DrawdownBrake brake = new(0.20m);
        brake.Update(100m, trendIsDown: false);
        brake.Update(79m, trendIsDown: false);
        Assert.False(brake.Engaged);

        brake.Update(81m, trendIsDown: true);
        Assert.False(brake.Engaged);

        brake.Update(80m, trendIsDown: true);
        Assert.True(brake.Engaged);
    }

    [Fact]
    public void Brake_is_released_by_the_trend_alone_and_then_measures_from_a_new_peak()
    {
        DrawdownBrake brake = new(0.20m);
        brake.Update(100m, trendIsDown: false);
        brake.Update(70m, trendIsDown: true);
        brake.Update(95m, trendIsDown: true);
        Assert.True(brake.Engaged);

        brake.Update(75m, trendIsDown: false);
        Assert.False(brake.Engaged);
        Assert.Equal(75m, brake.Peak);

        // 27% below the old peak, 3% below the new one.
        brake.Update(73m, trendIsDown: true);
        Assert.False(brake.Engaged);
    }

    [Fact]
    public void Rebalancing_beats_holding_when_a_coin_swings_and_comes_back()
    {
        // One coin gains a half and gives it back, the other stands still: 1.25 times 5/6 against 1.
        Textbook swing = Textbook.Of([[100m, 150m, 100m], [100m, 100m, 100m]]);

        Assert.Equal(Math.Log(1.25 * (1d - 1d / 6d)), swing.OverHolding, 10);
        Assert.Equal(0d, swing.HoldingOverAverageCoin, 10);
    }

    [Fact]
    public void Rebalancing_loses_to_holding_when_a_coin_keeps_running_although_the_textbook_gap_is_never_negative()
    {
        // One coin doubles twice, the other stands still: 1.5 times 1.5 against (4 + 1) / 2.
        Textbook run = Textbook.Of([[100m, 200m, 400m], [100m, 100m, 100m]]);

        Assert.Equal(Math.Log(2.25 / 2.5), run.OverHolding, 10);
        Assert.True(run.HalfGap >= 0d);
        Assert.True(run.OverAverageCoin > 0d);
    }

    [Fact]
    public void The_benchmark_keeps_its_share_in_the_coin_and_the_rest_in_cash()
    {
        Bar[] bars = [.. new[] { 100m, 200m, 100m }.Select((close, i) =>
        {
            Price price = new(close, 2);
            UnixNanos time = new(i * UnixNanos.NanosPerDay);
            return new Bar(Archive.Series("BTCUSDT"), price, price, price, price, new Quantity(1m, 0), time, time);
        })];

        Assert.Equal([1m, 2m, 1m], RunReport.Holding(bars, 1m).Equity.Select(e => e.Equity));
        Assert.Equal([1m, 1.5m, 1.125m], RunReport.Holding(bars, 0.5m).Equity.Select(e => e.Equity));
    }
}
