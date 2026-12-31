using Bytex.Core.Model.Data;

namespace Babyhex7.LiquidityGatedBookPressure;

/// <summary>
/// What the visible book can absorb. Every figure is computed from the levels as published; nothing beyond the last
/// visible level is assumed to exist.
/// </summary>
public static class BookLiquidity
{
    /// <summary>Sum of price times size over the levels given, in quote currency.</summary>
    public static decimal Notional(IEnumerable<BookLevel> levels)
    {
        ArgumentNullException.ThrowIfNull(levels);
        decimal total = 0m;
        foreach (BookLevel level in levels)
        {
            total += level.Price.Value * level.Size.Value;
        }

        return total;
    }

    /// <summary>
    /// The base quantity a taker can buy (walking <paramref name="levels"/>, best first) while its average price stays
    /// within <paramref name="maxSlippageBps"/> of <paramref name="reference"/>. Partial levels are allowed.
    /// Returns zero when even the first level is outside the bound.
    /// </summary>
    public static decimal QuantityWithinSlippage(IReadOnlyList<BookLevel> levels, decimal reference, decimal maxSlippageBps, bool buying)
    {
        ArgumentNullException.ThrowIfNull(levels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(reference);
        ArgumentOutOfRangeException.ThrowIfNegative(maxSlippageBps);

        // Average price bound: buying, avg <= ref * (1 + b); selling, avg >= ref * (1 - b).
        decimal bound = buying ? reference * (1m + maxSlippageBps / 10_000m) : reference * (1m - maxSlippageBps / 10_000m);
        decimal quantity = 0m;
        decimal cost = 0m;
        foreach (BookLevel level in levels)
        {
            decimal price = level.Price.Value;
            decimal size = level.Size.Value;
            bool levelInside = buying ? price <= bound : price >= bound;
            if (levelInside)
            {
                // The whole level keeps the average inside the bound, because the level itself is inside it.
                quantity += size;
                cost += size * price;
                continue;
            }

            // Take x of this level so that (cost + x * price) / (quantity + x) == bound.
            decimal x = (bound * quantity - cost) / (price - bound);
            if (x > 0m)
            {
                quantity += Math.Min(x, size);
            }

            break;
        }

        return quantity;
    }

    /// <summary>
    /// Average price for taking <paramref name="quantity"/> from <paramref name="levels"/>, best first, and how much of
    /// it the visible levels could not supply.
    /// </summary>
    public static (decimal AveragePrice, decimal Unfilled) Sweep(IReadOnlyList<BookLevel> levels, decimal quantity)
    {
        ArgumentNullException.ThrowIfNull(levels);
        ArgumentOutOfRangeException.ThrowIfNegative(quantity);
        decimal remaining = quantity;
        decimal cost = 0m;
        foreach (BookLevel level in levels)
        {
            if (remaining <= 0m)
            {
                break;
            }

            decimal take = Math.Min(remaining, level.Size.Value);
            cost += take * level.Price.Value;
            remaining -= take;
        }

        decimal filled = quantity - remaining;
        return (filled == 0m ? 0m : cost / filled, remaining);
    }

    /// <summary>Slippage of <paramref name="price"/> against <paramref name="reference"/> in basis points, positive when it cost the taker.</summary>
    public static decimal SlippageBps(decimal price, decimal reference, bool buying) =>
        (buying ? price - reference : reference - price) / reference * 10_000m;
}
