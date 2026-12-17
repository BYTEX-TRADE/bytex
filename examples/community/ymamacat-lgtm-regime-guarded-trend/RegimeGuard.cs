namespace RegimeGuardedTrend;

/// <summary>
/// What the guard decided on one bar, and the single reason that decided it.
/// </summary>
public enum GuardDecision
{
    /// <summary>Stay flat: at least one entry guard failed.</summary>
    Wait,

    /// <summary>Open the (single) long position.</summary>
    Enter,

    /// <summary>Keep the open long position.</summary>
    Hold,

    /// <summary>Close the open long position.</summary>
    Exit,
}

/// <summary>
/// The market snapshot the guard judges. Plain decimals so the rules can be
/// unit-tested without an engine, an instrument, or a clock.
/// </summary>
public readonly record struct GuardInput(
    decimal Close,
    decimal FastEma,
    decimal SlowEma,
    decimal SlowEmaSlope,
    decimal Atr,
    bool IsLong,
    decimal EntryPrice,
    decimal PeakClose,
    int BarsSinceExit);

/// <summary>
/// The thresholds the guard applies. Fractions are relative to price, so the
/// same configuration reads the same on a 50,000 USDT market and a 50 USDT one.
/// </summary>
public readonly record struct GuardParameters(
    decimal MinTrendSeparation,
    decimal MinAtrFraction,
    decimal MaxAtrFraction,
    int CooldownBars,
    decimal StopAtrMultiple,
    decimal TrailingAtrMultiple);

/// <summary>
/// Regime-Guarded Trend decision rules.
///
/// The bundled EMA-cross example trades every fast/slow cross. On the
/// deterministic sample catalog that is 86 round trips, and the 0.10% taker
/// fee on each side costs more than the crosses earn. This guard therefore
/// treats a cross as a suggestion, not an order. A long entry needs all of:
/// a trend that is separated, not merely touching (fast above slow by a
/// minimum fraction of price, close above slow, slow still rising); a
/// volatility regime that is alive but not disorderly (ATR as a fraction of
/// price inside a band); and a cooldown since the last exit, so a choppy
/// range cannot re-enter on the next bar. Exits do not wait for the opposite
/// cross alone: a hard ATR stop and an ATR trailing stop from the peak close
/// cut a trade whose regime has already broken.
/// </summary>
public static class RegimeGuard
{
    /// <summary>Judges one bar and returns the decision with its reason.</summary>
    public static (GuardDecision Decision, string Reason) Evaluate(GuardInput input, GuardParameters parameters)
    {
        if (input.Close <= 0m || input.Atr <= 0m)
        {
            return input.IsLong
                ? (GuardDecision.Hold, "no usable price or ATR yet")
                : (GuardDecision.Wait, "no usable price or ATR yet");
        }

        if (input.IsLong)
        {
            decimal hardStop = input.EntryPrice - (parameters.StopAtrMultiple * input.Atr);
            if (input.Close <= hardStop)
            {
                return (GuardDecision.Exit, "hard ATR stop");
            }

            decimal trailingStop = input.PeakClose - (parameters.TrailingAtrMultiple * input.Atr);
            if (input.Close <= trailingStop)
            {
                return (GuardDecision.Exit, "ATR trailing stop from peak close");
            }

            if (input.FastEma < input.SlowEma)
            {
                return (GuardDecision.Exit, "fast EMA crossed below slow EMA");
            }

            return (GuardDecision.Hold, "trend intact and stops not touched");
        }

        if (input.BarsSinceExit < parameters.CooldownBars)
        {
            return (GuardDecision.Wait, "cooldown after last exit");
        }

        decimal separation = (input.FastEma - input.SlowEma) / input.Close;
        if (separation < parameters.MinTrendSeparation)
        {
            return (GuardDecision.Wait, "trend separation below minimum");
        }

        if (input.Close <= input.SlowEma)
        {
            return (GuardDecision.Wait, "close not above slow EMA");
        }

        if (input.SlowEmaSlope <= 0m)
        {
            return (GuardDecision.Wait, "slow EMA not rising");
        }

        decimal atrFraction = input.Atr / input.Close;
        if (atrFraction < parameters.MinAtrFraction)
        {
            return (GuardDecision.Wait, "volatility too quiet for the fee");
        }

        if (atrFraction > parameters.MaxAtrFraction)
        {
            return (GuardDecision.Wait, "volatility too disorderly to size safely");
        }

        return (GuardDecision.Enter, "separated rising trend in a tradable volatility regime");
    }

    /// <summary>
    /// Sizes an entry from the loss the hard stop would realise, capped by a
    /// maximum quantity. A wider ATR therefore buys less, never more.
    /// </summary>
    public static decimal SizeFromRisk(decimal riskBudget, decimal atr, decimal stopAtrMultiple, decimal maxQuantity)
    {
        if (riskBudget <= 0m || atr <= 0m || stopAtrMultiple <= 0m || maxQuantity <= 0m)
        {
            return 0m;
        }

        decimal quantity = riskBudget / (stopAtrMultiple * atr);
        return Math.Min(quantity, maxQuantity);
    }
}
