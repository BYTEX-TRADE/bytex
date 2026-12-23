// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Slx202.DispersionRotation;

public sealed record DispersionConfig : StrategyConfig
{
    public required MarketKey[] Markets { get; init; }
    public required UnixNanos FlattenFrom { get; init; }
    public int MomentumHours { get; init; } = 168;
    public int SkipHours { get; init; } = 6;
    public int RiskHours { get; init; } = 96;
    public decimal EnterDispersion { get; init; } = 0.02m;
    public decimal ExitDispersion { get; init; } = 0.0125m;
    public decimal AnnualVolatility { get; init; } = 0.15m;
    public decimal GrossLimit { get; init; } = 0.45m;
    public decimal NameLimit { get; init; } = 0.30m;
    public decimal WeightBand { get; init; } = 0.025m;

    internal void Validate()
    {
        if (Markets is not { Length: 3 } || Markets.Any(m => string.IsNullOrWhiteSpace(m.Value)) ||
            Markets.Distinct().Count() != 3 || Markets.Select(m => m.Venue).Distinct().Count() != 1)
        {
            throw new ArgumentException("Choose three different markets on a single venue.");
        }

        if (MomentumHours is < 24 or > 2160 || SkipHours < 0 || SkipHours >= MomentumHours ||
            RiskHours is < 24 or > 2160 || FlattenFrom.Value <= 0 || FlattenFrom.Value % UnixNanos.NanosPerHour != 0)
        {
            throw new ArgumentException("Check the history windows, skip and terminal UTC hour.");
        }

        if (ExitDispersion < 0m || EnterDispersion <= ExitDispersion || EnterDispersion > 1m ||
            AnnualVolatility is <= 0m or > 1m || GrossLimit is <= 0m or > 0.90m ||
            NameLimit <= 0m || NameLimit > GrossLimit || WeightBand < 0m || WeightBand >= NameLimit)
        {
            throw new ArgumentException("Use ordered dispersion thresholds and bounded decimal weights.");
        }
    }
}
