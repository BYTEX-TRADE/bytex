using Bytex.Core.Model.Data;

namespace Bytex.Community.IFP;

public enum IfpSignal { NoTrade, Long, Short }

public enum IfpSignalRejection
{
    CurrentBarIsRevision,
    PreviousBarUnavailable,
    PreviousBarIsRevision,
    InvalidBarOrder,
    IchimokuWarmingUp,
    InvalidIchimokuValues,
    RsiWarmingUp,
    InvalidRsiValue,
    ImpulseUnavailable,
    ImpulseNotConfirmed,
    ImpulseInvalidStructure,
    ImpulseWrongDirection,
    ImpulseInvalidated,
    CloseNotAboveCloud,
    CloseNotBelowCloud,
    CloseOutsideRetracementZone,
    RsiNotAboveThreshold,
    RsiNotBelowThreshold,
    BreakoutNotConfirmed,
    AmbiguousDirectionalConditions,
}

/// <summary>Immutable snapshot needed to evaluate one completed candle without accessing indicator or order state.</summary>
public sealed record IfpSignalInput(
    Bar CurrentBar,
    Bar? PreviousCompletedBar,
    int CurrentCandleIndex,
    bool IchimokuReady,
    decimal? CloudTop,
    decimal? CloudBottom,
    bool RsiReady,
    decimal? Rsi,
    FibonacciImpulse? Impulse,
    IReadOnlyList<ConfirmedFractal>? SubsequentConfirmedSwings = null);

/// <summary>Signal plus complete per-direction diagnostics for the evaluated candle.</summary>
public sealed record IfpSignalResult(
    IfpSignal Signal,
    IReadOnlyList<IfpSignalRejection> LongRejections,
    IReadOnlyList<IfpSignalRejection> ShortRejections);

/// <summary>Deterministic, side-effect-free evaluator for completed IFP signal inputs.</summary>
public static class IfpSignalEvaluator
{
    public static IfpSignalResult Evaluate(IfpSignalInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        List<IfpSignalRejection> common = [];
        if (input.CurrentBar.IsRevision) common.Add(IfpSignalRejection.CurrentBarIsRevision);
        if (input.PreviousCompletedBar is null) common.Add(IfpSignalRejection.PreviousBarUnavailable);
        else if (input.PreviousCompletedBar.Value.IsRevision) common.Add(IfpSignalRejection.PreviousBarIsRevision);
        else if (input.PreviousCompletedBar.Value.EventTime >= input.CurrentBar.EventTime) common.Add(IfpSignalRejection.InvalidBarOrder);

        List<IfpSignalRejection> longReasons = [.. common];
        List<IfpSignalRejection> shortReasons = [.. common];
        bool ichimokuValid = input.IchimokuReady && input.CloudTop is > 0m && input.CloudBottom is > 0m;
        if (!input.IchimokuReady)
        {
            longReasons.Add(IfpSignalRejection.IchimokuWarmingUp);
            shortReasons.Add(IfpSignalRejection.IchimokuWarmingUp);
        }
        else if (!ichimokuValid || input.CloudTop < input.CloudBottom)
        {
            longReasons.Add(IfpSignalRejection.InvalidIchimokuValues);
            shortReasons.Add(IfpSignalRejection.InvalidIchimokuValues);
            ichimokuValid = false;
        }

        bool rsiValid = input.RsiReady && input.Rsi is >= 0m and <= 100m;
        if (!input.RsiReady)
        {
            longReasons.Add(IfpSignalRejection.RsiWarmingUp);
            shortReasons.Add(IfpSignalRejection.RsiWarmingUp);
        }
        else if (!rsiValid)
        {
            longReasons.Add(IfpSignalRejection.InvalidRsiValue);
            shortReasons.Add(IfpSignalRejection.InvalidRsiValue);
        }

        FibonacciImpulse? impulse = input.Impulse;
        if (impulse is null)
        {
            longReasons.Add(IfpSignalRejection.ImpulseUnavailable);
            shortReasons.Add(IfpSignalRejection.ImpulseUnavailable);
        }
        else
        {
            bool structureValid = impulse.Range > 0m &&
                (impulse.Direction == ImpulseDirection.Bullish
                    ? impulse.Origin.Kind == FractalKind.Low && impulse.End.Kind == FractalKind.High && impulse.End.Price > impulse.Origin.Price
                    : impulse.Origin.Kind == FractalKind.High && impulse.End.Kind == FractalKind.Low && impulse.End.Price < impulse.Origin.Price);
            bool confirmed = impulse.Origin.CandleIndex < impulse.End.CandleIndex &&
                impulse.Origin.CandleIndex < input.CurrentCandleIndex && impulse.End.CandleIndex < input.CurrentCandleIndex &&
                impulse.Origin.ConfirmedAtIndex <= input.CurrentCandleIndex && impulse.End.ConfirmedAtIndex <= input.CurrentCandleIndex;
            bool invalidated = input.SubsequentConfirmedSwings?.Any(s =>
                s.CandleIndex < input.CurrentCandleIndex && s.ConfirmedAtIndex <= input.CurrentCandleIndex &&
                s.CandleIndex > impulse.End.CandleIndex && impulse.IsInvalidatedBy(s)) == true;
            if (!structureValid)
            {
                longReasons.Add(IfpSignalRejection.ImpulseInvalidStructure);
                shortReasons.Add(IfpSignalRejection.ImpulseInvalidStructure);
            }
            if (!confirmed)
            {
                longReasons.Add(IfpSignalRejection.ImpulseNotConfirmed);
                shortReasons.Add(IfpSignalRejection.ImpulseNotConfirmed);
            }
            if (invalidated)
            {
                longReasons.Add(IfpSignalRejection.ImpulseInvalidated);
                shortReasons.Add(IfpSignalRejection.ImpulseInvalidated);
            }
            if (impulse.Direction != ImpulseDirection.Bullish) longReasons.Add(IfpSignalRejection.ImpulseWrongDirection);
            if (impulse.Direction != ImpulseDirection.Bearish) shortReasons.Add(IfpSignalRejection.ImpulseWrongDirection);
        }

        decimal close = input.CurrentBar.Close.Value;
        if (ichimokuValid)
        {
            if (close <= input.CloudTop!.Value) longReasons.Add(IfpSignalRejection.CloseNotAboveCloud);
            if (close >= input.CloudBottom!.Value) shortReasons.Add(IfpSignalRejection.CloseNotBelowCloud);
        }
        if (impulse is not null)
        {
            if (close < impulse.ZoneLow || close > impulse.ZoneHigh) longReasons.Add(IfpSignalRejection.CloseOutsideRetracementZone);
            if (close < impulse.ZoneLow || close > impulse.ZoneHigh) shortReasons.Add(IfpSignalRejection.CloseOutsideRetracementZone);
        }
        if (rsiValid)
        {
            if (input.Rsi!.Value <= 50m) longReasons.Add(IfpSignalRejection.RsiNotAboveThreshold);
            if (input.Rsi.Value >= 50m) shortReasons.Add(IfpSignalRejection.RsiNotBelowThreshold);
        }
        if (input.PreviousCompletedBar is { IsRevision: false } previous && !common.Contains(IfpSignalRejection.InvalidBarOrder))
        {
            if (close <= previous.High.Value) longReasons.Add(IfpSignalRejection.BreakoutNotConfirmed);
            if (close >= previous.Low.Value) shortReasons.Add(IfpSignalRejection.BreakoutNotConfirmed);
        }

        bool longReady = longReasons.Count == 0;
        bool shortReady = shortReasons.Count == 0;
        if (longReady && shortReady)
        {
            longReasons.Add(IfpSignalRejection.AmbiguousDirectionalConditions);
            shortReasons.Add(IfpSignalRejection.AmbiguousDirectionalConditions);
            return new(IfpSignal.NoTrade, longReasons, shortReasons);
        }
        if (longReady) return new(IfpSignal.Long, longReasons, shortReasons);
        if (shortReady) return new(IfpSignal.Short, longReasons, shortReasons);
        return new(IfpSignal.NoTrade, longReasons, shortReasons);
    }
}
