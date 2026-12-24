using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Sireadell.Clocks168;

/// <summary>Whose votes decide the holding.</summary>
public enum ClockMode
{
    /// <summary>The submitted rule: all 168 clocks vote, each with one 168th of the holding.</summary>
    Ensemble,

    /// <summary>Control: clock number <see cref="ClocksConfig.Clock"/> runs the whole account alone.</summary>
    Single,

    /// <summary>Control: the clocks whose number leaves remainder <see cref="ClocksConfig.Clock"/> when divided by <see cref="ClocksConfig.Teams"/>.</summary>
    Team,

    /// <summary>Control: always hold the maximum, with the same band, no votes and no stop.</summary>
    Hold,
}

public sealed record ClocksConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    /// <summary>Must be a one hour time series: a clock is an hour of the week.</summary>
    public required CandleSeries CandleSeries { get; init; }

    public ClockMode Mode { get; init; } = ClockMode.Ensemble;

    /// <summary>For <see cref="ClockMode.Single"/> the hour of the UTC week, Monday 00:00 = 0, up to 167. For <see cref="ClockMode.Team"/> the team number.</summary>
    public int Clock { get; init; }

    /// <summary>For <see cref="ClockMode.Team"/>: how many equal teams the 168 clocks are dealt into. 2 gives the even and the odd clocks.</summary>
    public int Teams { get; init; } = 2;

    /// <summary>How many of its own earlier weekly closes a clock averages.</summary>
    public int Weeks { get; init; } = 10;

    /// <summary>The most the coin may be as a share of equity. The account is a cash account: no leverage.</summary>
    public decimal MaxExposure { get; init; } = 0.95m;

    /// <summary>Trade only when the holding is this share of equity away from its target.</summary>
    public decimal Band { get; init; } = 0.02m;

    /// <summary>How far the resting stop sits below the best hourly close of the last 168 hours of the holding.</summary>
    public decimal StopFraction { get; init; } = 0.20m;
}
