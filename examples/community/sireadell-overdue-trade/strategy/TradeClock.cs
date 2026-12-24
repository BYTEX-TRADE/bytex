namespace Sireadell.OverdueTrade;

/// <summary>What one open trade has used so far, in movement and in candles.</summary>
public sealed class TradeClock
{
    public TradeClock(decimal entryPrice)
        : this(entryPrice, 0m, entryPrice, 0)
    {
    }

    /// <summary>Puts a clock back as it was when it was saved.</summary>
    public TradeClock(decimal entryPrice, decimal used, decimal previous, int bars)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(entryPrice);
        EntryPrice = entryPrice;
        Used = used;
        Previous = previous;
        Bars = bars;
    }

    public decimal EntryPrice { get; }

    /// <summary>Squared changes added up since the fill, close to close, the first one measured from the fill price.</summary>
    public decimal Used { get; private set; }

    /// <summary>The price the next change is measured from.</summary>
    public decimal Previous { get; private set; }

    /// <summary>Candles closed since the fill, the candle of the fill included.</summary>
    public int Bars { get; private set; }

    public void Add(decimal close)
    {
        decimal change = close - Previous;
        Used += change * change;
        Previous = close;
        Bars++;
    }

    public bool IsOverdue(ExitClock clock, decimal stopFraction, decimal targetFraction, decimal overdueFactor, int maxBars) => clock switch
    {
        ExitClock.Movement => Used >= overdueFactor * MovementRule.Budget(EntryPrice, stopFraction, targetFraction),
        ExitClock.Bars => Bars >= maxBars,
        _ => false,
    };
}
