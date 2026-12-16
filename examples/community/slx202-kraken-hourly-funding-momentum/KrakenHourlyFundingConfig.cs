// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Slx202.KrakenMomentum;

public sealed record KrakenHourlyFundingConfig : StrategyConfig
{
    public int BreakoutBars { get; init; } = 18;
    public int AtrBars { get; init; } = 14;
    public decimal MinAtrFraction { get; init; } = 0.003m;
    public decimal MaxAtrFraction { get; init; } = 0.035m;
    public decimal HotHourlyRate { get; init; } = 0.000025m;
    public decimal ReversalRate { get; init; } = 0.000010m;
    public decimal StopAtr { get; init; } = 2.5m;
    public decimal TrailAtr { get; init; } = 3.5m;
    public decimal TightTrailAtr { get; init; } = 1.25m;
    public decimal RiskFraction { get; init; } = 0.005m;
    public decimal NotionalCap { get; init; } = 0.5m;
    public decimal DrawdownLimit { get; init; } = 0.08m;
    public UnixNanos? FlatAt { get; init; }

    internal void Validate()
    {
        if (OmsType != OmsType.Netting || BreakoutBars is < 2 or > 250 || AtrBars is < 2 or > 250 ||
            MinAtrFraction <= 0m || MinAtrFraction >= MaxAtrFraction || MaxAtrFraction >= 1m)
        {
            throw new ArgumentException("Require netting, 2–250 four-hour bars per window and ordered ATR fractions in (0,1).");
        }

        if (ReversalRate <= 0m || HotHourlyRate <= ReversalRate || HotHourlyRate >= 1m ||
            TightTrailAtr <= 0m || TightTrailAtr >= TrailAtr || StopAtr <= 0m || Math.Max(StopAtr, TrailAtr) > 50m)
        {
            throw new ArgumentException("Check reversal and heat thresholds, stop distance and trailing distances.");
        }

        if (RiskFraction <= 0m || RiskFraction >= DrawdownLimit || DrawdownLimit >= 1m ||
            NotionalCap is <= 0m or > 1m || FlatAt is { } end && (end.Value <= 0 || end.Value % UnixNanos.NanosPerHour != 0))
        {
            throw new ArgumentException("Require risk below drawdown, positive exposure up to 1x and an hourly flattening time.");
        }
    }
}
