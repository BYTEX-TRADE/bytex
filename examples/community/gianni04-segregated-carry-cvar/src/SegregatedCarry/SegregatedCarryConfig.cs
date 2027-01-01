using System.Globalization;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace SegregatedCarry;

/// <summary>One hedged asset: the spot leg, the perp leg and the key the signal funding is published on.</summary>
public sealed record AssetConfig
{
    public required string Name { get; init; }
    public required MarketKey Spot { get; init; }
    public required MarketKey Perp { get; init; }
    public required MarketKey Signal { get; init; }
}

public sealed record SegregatedCarryConfig : StrategyConfig
{
    public required IReadOnlyList<AssetConfig> Assets { get; init; }
    public decimal Alpha { get; init; } = 0.60m;
    public decimal Kappa { get; init; } = 1.5m;
    public int LookbackDays { get; init; } = 7;
    public int HorizonDays { get; init; } = 30;
    public decimal EntryMultiple { get; init; } = 1m;
    public decimal Deadband { get; init; } = 0.10m;

    /// <summary>"equal" or "carryOverCvar".</summary>
    public string Weights { get; init; } = "carryOverCvar";

    public bool Lar { get; init; } = true;
    public bool BasisRisk { get; init; } = true;
    public bool Gz { get; init; } = true;
    public bool Unified { get; init; }

    /// <summary>"yyyy-MM-ddTHH:mm:ssZ"; no order before it. Empty: only the history requirement applies.</summary>
    public string TradingStart { get; init; } = "";

    /// <summary>"yyyy-MM-ddTHH:mm:ssZ"; from this bar on everything is closed and nothing opened. Empty: never.</summary>
    public string FlattenAt { get; init; } = "";

    /// <summary>Taker fee INCLUDING the fixed slippage, per fill; the venue must charge the same.</summary>
    public decimal SpotTakerFee { get; init; } = 0.0012m;

    public decimal PerpTakerFee { get; init; } = 0.0007m;
    public decimal OpenBand { get; init; } = 0.01m;
    public decimal ReduceBand { get; init; } = 0.10m;
    public decimal LarRestore { get; init; } = 1.25m;
    public int ExcursionDays { get; init; } = 3;
    public int RiskWindowDays { get; init; } = 365;
    public int MinHistoryDays { get; init; } = 60;
    public decimal BasisLimit { get; init; } = 0.01m;
    public decimal DrawdownLimit { get; init; } = 0.05m;
    public decimal UnifiedCap { get; init; } = 0.90m;

    /// <summary>Venue leverage of the margin venue (initial margin only).</summary>
    public decimal Leverage { get; init; } = 20m;

    public int CooldownHours { get; init; } = 24;
    public int TransferDelayHours { get; init; } = 24;
    public decimal TransferThreshold { get; init; } = 0.05m;

    /// <summary>Name shared with the venues' transfer modules; unique per run.</summary>
    public required string Channel { get; init; }

    /// <summary>Third cash venue holding money in transit; empty: both legs move when it lands.</summary>
    public string BridgeVenue { get; init; } = "BRIDGE";

    public string? RiskLogPath { get; init; }
    public string? EventLogPath { get; init; }

    public UnixNanos? Start => Stamp(TradingStart);
    public UnixNanos? End => Stamp(FlattenAt);

    private static UnixNanos? Stamp(string text) => text.Length == 0
        ? null
        : UnixNanos.FromDateTimeOffset(DateTimeOffset.ParseExact(text, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal));

    public void Validate()
    {
        if (Assets.Count == 0 || Assets.Select(a => a.Name).Distinct(StringComparer.Ordinal).Count() != Assets.Count)
        {
            throw new ArgumentException("assets must be non-empty with distinct names.");
        }

        // A hyphen in a venue name breaks Cache.AccountForVenue, which silently disables the pre-trade balance checks.
        if (Assets.SelectMany(a => new[] { a.Spot, a.Perp }).Select(k => k.Venue.Value).Append(BridgeVenue).Any(v => v.Contains('-', StringComparison.Ordinal)))
        {
            throw new ArgumentException("venue names must not contain '-'.");
        }

        foreach (AssetConfig a in Assets)
        {
            if (Unified != (a.Spot.Venue == a.Perp.Venue) || a.Spot.Venue != Assets[0].Spot.Venue || a.Perp.Venue != Assets[0].Perp.Venue)
            {
                throw new ArgumentException("unified needs one venue for both legs, segregated two; all assets share them.");
            }
        }

        if (Weights is not ("equal" or "carryOverCvar"))
        {
            throw new ArgumentException($"weights must be equal or carryOverCvar, not '{Weights}'.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Alpha);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(Alpha, 1m);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Kappa);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(LookbackDays);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(HorizonDays);
        ArgumentOutOfRangeException.ThrowIfNegative(EntryMultiple);
        ArgumentOutOfRangeException.ThrowIfNegative(Deadband);
        ArgumentOutOfRangeException.ThrowIfNegative(SpotTakerFee);
        ArgumentOutOfRangeException.ThrowIfNegative(PerpTakerFee);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(OpenBand);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ReduceBand);
        ArgumentOutOfRangeException.ThrowIfLessThan(LarRestore, 1m);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ExcursionDays);
        ArgumentOutOfRangeException.ThrowIfLessThan(RiskWindowDays, LookbackDays);
        ArgumentOutOfRangeException.ThrowIfNegative(MinHistoryDays);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(BasisLimit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(DrawdownLimit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Leverage);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(TransferDelayHours);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(TransferThreshold);
        ArgumentOutOfRangeException.ThrowIfNegative(CooldownHours);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(UnifiedCap);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(DrawdownLimit, 1m);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(ReduceBand, 1m);
        ArgumentException.ThrowIfNullOrEmpty(Channel);
        _ = (Start, End);
    }
}
