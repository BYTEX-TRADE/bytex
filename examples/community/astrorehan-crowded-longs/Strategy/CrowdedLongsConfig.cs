using Bytex.Core.Trading;

namespace Astrorehan.CrowdedLongs;

public sealed record CrowdedLongsConfig : StrategyConfig
{
    /// <summary>Where the perpetuals trade.</summary>
    public string Venue { get; init; } = "BINANCE";

    /// <summary>Name under which the long/short ratios arrive, as daily candles that open at the top trader ratio and close at the
    /// accounts ratio. Nothing is traded there.</summary>
    public string CrowdVenue { get; init; } = "CROWD";

    /// <summary>First day whose data may open a position.</summary>
    public DateOnly FirstDay { get; init; } = new(2022, 3, 1);

    /// <summary>From this day on the strategy only closes what it holds.</summary>
    public DateOnly LastDay { get; init; } = DateOnly.MaxValue;

    /// <summary>Hours after midnight UTC at which the orders are sent. The decision uses nothing from after midnight.</summary>
    public int EntryHour { get; init; } = 1;

    /// <summary>How many of the most traded perpetuals are ranked.</summary>
    public int UniverseSize { get; init; } = 30;

    public int UniverseDays { get; init; } = 90;

    /// <summary>Coins bought, and coins sold short.</summary>
    public int PerSide { get; init; } = 6;

    public int RecentDays { get; init; } = 7;

    public int RecentNeeded { get; init; } = 5;

    public int BaselineDays { get; init; } = 365;

    public int BaselineNeeded { get; init; } = 60;

    /// <summary>A ratio is left out on days when fewer coins than this have it.</summary>
    public int MinimumRanked { get; init; } = 20;

    public int VolatilityDays { get; init; } = 60;

    public int VolatilityNeeded { get; init; } = 54;

    /// <summary>The book is split into this many slices. One is renewed each day, so each is held this many days.</summary>
    public int HoldingDays { get; init; } = 14;

    /// <summary>Long exposure as a share of equity. The short side gets the same.</summary>
    public decimal ExposurePerSide { get; init; } = 0.35m;
}
