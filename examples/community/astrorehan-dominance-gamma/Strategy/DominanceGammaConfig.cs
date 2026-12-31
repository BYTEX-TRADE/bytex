using Bytex.Core.Trading;

namespace Astrorehan.DominanceGamma;

public sealed record DominanceGammaConfig : StrategyConfig
{
    /// <summary>Where the perpetuals trade.</summary>
    public string Venue { get; init; } = "BINANCE";

    /// <summary>The contract on the index. Always held long.</summary>
    public string IndexContract { get; init; } = "BTCDOMUSDT";

    /// <summary>The coin the index measures against all others.</summary>
    public string Numerator { get; init; } = "BTCUSDT";

    /// <summary>Series with the published index price. Nothing is traded there.</summary>
    public string IndexMarket { get; init; } = "bx-market:v2/INDEX/BTCDOM";

    /// <summary>First day with a position, and the day from which the seven-day steps are counted.</summary>
    public DateOnly FirstDay { get; init; } = new(2021, 7, 15);

    /// <summary>From this day on the strategy only closes what it holds.</summary>
    public DateOnly LastDay { get; init; } = DateOnly.MaxValue;

    /// <summary>Hours after midnight UTC at which the orders are sent. The weights use nothing from after midnight.</summary>
    public int EntryHour { get; init; } = 1;

    /// <summary>Index position as a multiple of equity. The hedge follows from it.</summary>
    public decimal Exposure { get; init; } = 1m;

    /// <summary>How many coins, by turnover, may be part of the hedge. Every contract with data is taken for a coin.</summary>
    public int Candidates { get; init; } = 20;

    public int TurnoverDays { get; init; } = 30;

    public int TurnoverNeeded { get; init; } = 20;

    /// <summary>Hours of returns from which the index weights are recovered.</summary>
    public int FitHours { get; init; } = 720;

    /// <summary>When no more than this share of the hours is known, the old weights stay.</summary>
    public double FitNeeded { get; init; } = 0.7;

    public int FitEveryDays { get; init; } = 7;

    /// <summary>A coin with a smaller weight is left out.</summary>
    public double MinimumWeight { get; init; } = 0.003;

    /// <summary>A leg is traded only when it is this far from its target, as a share of the target.</summary>
    public decimal Band { get; init; } = 0.10m;

    /// <summary>Targets below this share of equity get the band of a leg of this size.</summary>
    public decimal BandFloor { get; init; } = 0.02m;

    /// <summary>While the index position is being built, the hedge has the size of the part that is filled. From this part on it is full.</summary>
    public decimal FullFrom { get; init; } = 0.80m;
}
