using Babyhex7.LiquidityGatedBookPressure;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Babyhex7.LiquidityGatedBookPressure.Tests;

// Expected values are worked out by hand in the comments, not taken from the code under test.
public sealed class BookLiquidityTests
{
    private static BookLevel L(decimal price, decimal size) => new(new Price(price, 2), new Quantity(size, 5));

    // Asks: 100.00 x1, 100.02 x2, 100.10 x5.
    private static readonly BookLevel[] Asks = [L(100.00m, 1m), L(100.02m, 2m), L(100.10m, 5m)];

    // Bids: 99.98 x1, 99.95 x4.
    private static readonly BookLevel[] Bids = [L(99.98m, 1m), L(99.95m, 4m)];

    [Fact]
    public void Buying_within_one_basis_point_takes_the_first_level_and_part_of_the_second()
    {
        // bound = 100 * 1.0001 = 100.01. Level 1 (100.00) fits whole: q = 1, cost = 100.
        // Level 2: x = (100.01 * 1 - 100) / (100.02 - 100.01) = 1, so q = 2 and the average is exactly 100.01.
        Assert.Equal(2m, BookLiquidity.QuantityWithinSlippage(Asks, 100m, 1m, buying: true));
    }

    [Fact]
    public void Buying_within_five_basis_points_reaches_into_the_third_level()
    {
        // bound = 100.05. Levels 1-2 fit: q = 3, cost = 300.04.
        // Level 3: x = (100.05 * 3 - 300.04) / (100.10 - 100.05) = 0.11 / 0.05 = 2.2, so q = 5.2.
        Assert.Equal(5.2m, BookLiquidity.QuantityWithinSlippage(Asks, 100m, 5m, buying: true));
    }

    [Fact]
    public void Nothing_can_be_bought_when_the_best_ask_is_already_outside_the_bound()
    {
        // bound = 99.90 * 1.0001 = 99.90999, below the best ask of 100.00.
        Assert.Equal(0m, BookLiquidity.QuantityWithinSlippage(Asks, 99.90m, 1m, buying: true));
    }

    [Fact]
    public void Selling_within_three_basis_points_takes_half_of_the_second_bid()
    {
        // bound = 100 * 0.9997 = 99.97. Level 1 (99.98) fits: q = 1, cost = 99.98.
        // Level 2: x = (99.97 - 99.98) / (99.95 - 99.97) = 0.5, so q = 1.5 and the average is 99.97.
        Assert.Equal(1.5m, BookLiquidity.QuantityWithinSlippage(Bids, 100m, 3m, buying: false));
    }

    [Fact]
    public void A_sweep_reports_the_average_price_of_the_levels_it_walked()
    {
        // 1 @ 100.00 + 2 @ 100.02 + 1 @ 100.10 = 400.14 for 4, average 100.035.
        (decimal average, decimal unfilled) = BookLiquidity.Sweep(Asks, 4m);
        Assert.Equal(100.035m, average);
        Assert.Equal(0m, unfilled);
    }

    [Fact]
    public void A_sweep_larger_than_the_visible_book_reports_what_it_could_not_fill()
    {
        // Visible size is 8: 100 + 200.04 + 500.50 = 800.54, average 100.0675, and 2 of the 10 are left.
        (decimal average, decimal unfilled) = BookLiquidity.Sweep(Asks, 10m);
        Assert.Equal(100.0675m, average);
        Assert.Equal(2m, unfilled);
    }

    [Fact]
    public void Slippage_is_positive_when_it_cost_the_taker()
    {
        Assert.Equal(5m, BookLiquidity.SlippageBps(100.05m, 100m, buying: true));
        Assert.Equal(3m, BookLiquidity.SlippageBps(99.97m, 100m, buying: false));
        Assert.Equal(-5m, BookLiquidity.SlippageBps(99.95m, 100m, buying: true));
    }

    [Fact]
    public void Notional_is_price_times_size_summed()
    {
        // 100 + 200.04 + 500.50
        Assert.Equal(800.54m, BookLiquidity.Notional(Asks));
    }
}
