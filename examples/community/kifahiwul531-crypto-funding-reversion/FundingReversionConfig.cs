using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Bytex.Community.FundingReversion;

public sealed record FundingReversionConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }
    public required CandleSeries CandleSeries { get; init; }

    public int FundingWindow { get; init; } = 42;
    public decimal EntryZ { get; init; } = 1.5m;
    public decimal ExitZ { get; init; } = 0.25m;
    public decimal MinAbsRate { get; init; } = 0.000025m;

    public int EmaPeriod { get; init; } = 48;
    public int AtrPeriod { get; init; } = 14;
    public int RsiPeriod { get; init; } = 14;
    public int AdxPeriod { get; init; } = 14;
    public decimal StretchAtr { get; init; } = 1.5m;
    public decimal RsiExtreme { get; init; } = 60m;
    public decimal MaxAdx { get; init; } = 30m;
    public decimal RetestAtr { get; init; } = 0.25m;

    public decimal RiskFraction { get; init; } = 0.0035m;
    public decimal MaxLeverage { get; init; } = 0.5m;
    public decimal MaxNotional { get; init; } = 5_000m;
    public decimal StopAtr { get; init; } = 1.75m;
    public decimal BreakevenAtr { get; init; } = 1m;
    public decimal TrailAtr { get; init; } = 1.25m;
    public int MaxHoldHours { get; init; } = 24;
    public int CooldownHours { get; init; } = 12;
    public decimal MaxDrawdown { get; init; } = 0.05m;

    public void Validate()
    {
        if (MarketKey == default || CandleSeries != new CandleSeries(MarketKey, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last)))
        {
            throw new ArgumentException("Supply the market's one-hour provider series of last prices.", nameof(CandleSeries));
        }

        if (OmsType == OmsType.Hedging)
        {
            throw new ArgumentException("This strategy requires a netting account.", nameof(OmsType));
        }

        Period(FundingWindow, nameof(FundingWindow));
        Period(EmaPeriod, nameof(EmaPeriod));
        Period(AtrPeriod, nameof(AtrPeriod));
        Period(RsiPeriod, nameof(RsiPeriod));
        Period(AdxPeriod, nameof(AdxPeriod));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(EntryZ);
        ArgumentOutOfRangeException.ThrowIfNegative(ExitZ);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(ExitZ, EntryZ);
        Fraction(MinAbsRate, nameof(MinAbsRate));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(RsiExtreme, 50m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(RsiExtreme, 100m);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxAdx);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxAdx, 100m);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(StretchAtr);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(RetestAtr);
        Fraction(RiskFraction, nameof(RiskFraction));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxLeverage);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxNotional);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(StopAtr);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(BreakevenAtr);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(TrailAtr);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxHoldHours);
        ArgumentOutOfRangeException.ThrowIfNegative(CooldownHours);
        Fraction(MaxDrawdown, nameof(MaxDrawdown));

        static void Period(int value, string name) => ArgumentOutOfRangeException.ThrowIfLessThan(value, 2, name);

        static void Fraction(decimal value, string name)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value, name);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value, 1m, name);
        }
    }
}
