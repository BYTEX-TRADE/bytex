using Bytex.Core.Model.Data;
using Bytex.Core.Trading;

namespace Floorkeeper.Strategies.Loan;

public sealed record LoanGuardConfig : StrategyConfig
{
    /// <summary>Hourly candles of the coin.</summary>
    public required CandleSeries SpotBars { get; init; }

    /// <summary>Hourly candles of the perpetual contract on the same coin.</summary>
    public required CandleSeries PerpBars { get; init; }

    /// <summary>False opens the same loan and then does nothing, which is what the rule is compared with.</summary>
    public bool Guard { get; init; } = true;

    /// <summary>The loan as a share of the coin's value on the first day; 0 is coin without a loan.</summary>
    public decimal OpeningLtv { get; init; } = 0.50m;

    /// <summary>The biggest fall between two checks the loan must survive. This is the one risk setting.</summary>
    public decimal WorstDrop { get; init; } = 0.50m;

    /// <summary>What must be left after that fall, as a multiple of the floor.</summary>
    public decimal SafetyLine { get; init; } = 1.10m;

    public int CheckEveryHours { get; init; } = 4;

    /// <summary>Protection is added as soon as it lacks this share of the floor.</summary>
    public decimal AddBand { get; init; } = 0.01m;

    /// <summary>Protection is reduced only when it exceeds the need by this share of the floor.</summary>
    public decimal TrimBand { get; init; } = 0.09m;

    /// <summary>A short that pays more than this in 24 hours is closed, and coin is sold instead. With 0 there is never a short, only coin sales.</summary>
    public decimal MaxFundingPerDay { get; init; } = 0.005m;

    internal void Validate()
    {
        Require(OpeningLtv is >= 0m and <= 0.50m, "openingLtv", "0 to 0.50");
        Require(WorstDrop is > 0m and < 1m, "worstDrop", "between 0 and 1");
        Require(SafetyLine >= 1m, "safetyLine", "1 or more");
        Require(CheckEveryHours is 1 or 2 or 3 or 4 or 6 or 8 or 12 or 24, "checkEveryHours", "a whole number of hours that divides a day");
        Require(AddBand > 0m, "addBand", "above 0");
        Require(TrimBand > 0m, "trimBand", "above 0");
        Require(MaxFundingPerDay >= 0m, "maxFundingPerDay", "0 or more");
    }

    private static void Require(bool holds, string setting, string rule)
    {
        if (!holds)
        {
            throw new ArgumentException($"LoanGuard: '{setting}' must be {rule}.");
        }
    }
}
