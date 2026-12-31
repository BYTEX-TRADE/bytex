using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace DepthWedge;

/// <summary>Strategy configuration. The defaults are the locked values of the specification.</summary>
public sealed record DepthWedgeConfig : StrategyConfig
{
    public MarketKey MarketKey { get; init; }

    /// <summary>Book levels the features read: 25, or 1 (ablation). Subscription and execution are unaffected.</summary>
    public int DepthLevels { get; init; } = 25;

    /// <summary>Placebo: negates the signal.</summary>
    public bool InvertSignal { get; init; }

    /// <summary>Window of the wedge and OFI persistence sums (two books a minute).</summary>
    public int WindowMinutes { get; init; } = 120;

    /// <summary>Lag of the past move, and length of the window it is averaged over.</summary>
    public int HorizonMinutes { get; init; } = 60;

    /// <summary>The mean past move must reach this for a signal.</summary>
    public decimal GateBps { get; init; } = 28m;

    /// <summary>"postOnly" (GTC at own best) or "market".</summary>
    public string EntryMode { get; init; } = "postOnly";

    public bool QueueShield { get; init; } = true;

    public int EntryTtlMinutes { get; init; } = 5;

    public int MaxHoldMinutes { get; init; } = 120;

    public decimal StopBps { get; init; } = 80m;

    /// <summary>0 disables the take profit.</summary>
    public decimal TakeBps { get; init; } = 80m;

    public int CooldownMinutes { get; init; } = 60;

    public bool ExitOnOpposite { get; init; } = true;

    public decimal NotionalFraction { get; init; } = 0.9m;

    public int MaxEntriesPerDay { get; init; } = 6;

    /// <summary>Throws on a configuration that cannot trade sensibly.</summary>
    public void Validate()
    {
        if (DepthLevels is not (1 or 25))
        {
            throw new ArgumentException($"depthLevels must be 1 or 25, not {DepthLevels}.");
        }

        if (EntryMode is not ("postOnly" or "market"))
        {
            throw new ArgumentException($"entryMode must be postOnly or market, not '{EntryMode}'.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(WindowMinutes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(WindowMinutes, 1440);

        // The mean past move needs 30 valid books.
        ArgumentOutOfRangeException.ThrowIfLessThan(HorizonMinutes, 15);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(HorizonMinutes, 720);
        ArgumentOutOfRangeException.ThrowIfNegative(GateBps);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(EntryTtlMinutes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxHoldMinutes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(StopBps);
        ArgumentOutOfRangeException.ThrowIfNegative(TakeBps);
        ArgumentOutOfRangeException.ThrowIfNegative(CooldownMinutes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(NotionalFraction);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(NotionalFraction, 1m);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxEntriesPerDay);
    }
}
