using Bytex.Indicators;

namespace Chuyyakamil.ResidualMomentum;

/// <summary>Signal, sizing, hedge, stop and brake rules as plain functions of numbers.</summary>
public static class BookRules
{
    /// <summary>
    /// +1 long, -1 short, 0 flat. A position opens at |t| >= entry and closes when t crosses zero.
    /// A closed gate or a stopped coin blocks new positions and leaves an open one to its own exit.
    /// </summary>
    public static int NextSide(int side, decimal tStat, decimal entry, bool mayOpen)
    {
        if (mayOpen && Math.Abs(tStat) >= entry)
        {
            return Math.Sign(tStat);
        }

        return side * tStat > 0m ? side : 0;
    }

    /// <summary>True when coins still move enough on their own for the residual to mean something.</summary>
    public static bool GateOpen(IReadOnlyCollection<decimal> rSquared, decimal max) =>
        rSquared.Count > 0 && rSquared.Average() <= max;

    /// <summary>Share of equity that gives one coin an equal slice of the yearly residual volatility target.</summary>
    public static decimal Weight(int side, decimal dailyResidualVol, decimal yearlyTarget, int coins, decimal cap)
    {
        decimal perCoin = yearlyTarget / DecimalMath.Sqrt(coins);
        return side * Math.Min(cap, perCoin / (dailyResidualVol * DecimalMath.Sqrt(365m)));
    }

    /// <summary>BTC weight that cancels the beta of the coin weights.</summary>
    public static decimal Hedge(IEnumerable<(decimal Weight, decimal Beta)> legs) => -legs.Sum(l => l.Weight * l.Beta);

    /// <summary>Factor that brings coins plus hedge under the gross limit.</summary>
    public static decimal GrossScale(IEnumerable<decimal> weights, decimal maxGross)
    {
        decimal gross = weights.Sum(Math.Abs);
        return gross > maxGross ? maxGross / gross : 1m;
    }

    /// <summary>Whether a leg has lost more than the allowed number of daily residual deviations, BTC move removed.</summary>
    public static bool StopHit(int side, decimal coinMove, decimal btcMove, decimal beta, decimal dailyResidualVol, decimal sigmas) =>
        side * (coinMove - (beta * btcMove)) <= -sigmas * dailyResidualVol;
}

/// <summary>Flattens the book after a fall from the equity peak and waits before trading again.</summary>
public sealed class DrawdownBrake(decimal limit, long pauseNanos)
{
    public decimal Peak { get; private set; }

    public long PausedUntil { get; private set; }

    /// <summary>Returns true while the book has to stay flat.</summary>
    public bool Update(decimal equity, long now)
    {
        if (now < PausedUntil)
        {
            return true;
        }

        if (PausedUntil != 0L)
        {
            PausedUntil = 0L;
            Peak = equity;
        }

        Peak = Math.Max(Peak, equity);
        if (equity > Peak * (1m - limit))
        {
            return false;
        }

        PausedUntil = now + pauseNanos;
        return true;
    }

    public void Restore(decimal peak, long pausedUntil)
    {
        Peak = peak;
        PausedUntil = pausedUntil;
    }
}
