// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Model;
using Bytex.Core.Trading;

namespace Slx202.BybitCarry;

public sealed record BybitFundingCarryConfig : StrategyConfig
{
    public int Settlements { get; init; } = 3;
    public decimal ShortThreshold { get; init; } = 0.0001m;
    public decimal LongThreshold { get; init; } = 0m;
    public int EmaHours { get; init; } = 120;
    public int AtrHours { get; init; } = 24;
    public decimal StopAtr { get; init; } = 3m;
    public decimal TargetR { get; init; } = 2.5m;
    public int MaxHoldHours { get; init; } = 72;
    public int CooldownHours { get; init; } = 24;
    public decimal RiskFraction { get; init; } = 0.0025m;
    public decimal NotionalFraction { get; init; } = 0.35m;
    public decimal DailyLossLimit { get; init; } = 0.01m;
    public decimal DrawdownLimit { get; init; } = 0.08m;

    internal void Validate()
    {
        if (OmsType != OmsType.Netting || Settlements < 2 || EmaHours < 2 || AtrHours < 2 ||
            CooldownHours is < 0 or > 8760 || MaxHoldHours is < 8 or > 8760)
        {
            throw new ArgumentException("Use netting, windows of at least two samples and valid cooldown and holding hours.");
        }

        if (ShortThreshold is <= 0m or >= 1m || LongThreshold is > 0m or <= -1m || StopAtr <= 0m || TargetR <= 0m)
        {
            throw new ArgumentException("Require nonpositive long and positive short funding thresholds, and positive stop and target multiples.");
        }

        if (RiskFraction <= 0m || RiskFraction > DailyLossLimit || DailyLossLimit > DrawdownLimit ||
            DrawdownLimit >= 1m || NotionalFraction is <= 0m or > 1m)
        {
            throw new ArgumentException("Use 0 < risk <= daily loss <= drawdown < 1 and notional fraction in (0, 1].");
        }
    }
}
