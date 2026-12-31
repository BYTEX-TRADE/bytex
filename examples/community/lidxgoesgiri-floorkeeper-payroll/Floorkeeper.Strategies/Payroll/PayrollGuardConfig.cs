using Bytex.Core.Model.Data;
using Bytex.Core.Trading;

namespace Floorkeeper.Strategies.Payroll;

public sealed record PayrollGuardConfig : StrategyConfig
{
    /// <summary>Hourly candles of the coin.</summary>
    public required CandleSeries Bars { get; init; }

    /// <summary>The wages of one month, in the currency the coin is priced in.</summary>
    public required decimal Wage { get; init; }

    /// <summary>How many months of wages there are to pay.</summary>
    public required int Months { get; init; }

    /// <summary>False sells only what the next payday needs, two days before it, which is what the rule is compared with.</summary>
    public bool Guard { get; init; } = true;

    /// <summary>False keeps to the guard at the first check only and sells for the next payday after that, which is the other thing the rule is compared with.</summary>
    public bool Rebalance { get; init; } = true;

    /// <summary>The share of the money that goes into the coin at the start if there is no coin yet. It is for a backtest; a treasury that is in the coin leaves it out.</summary>
    public decimal OpeningShare { get; init; }

    /// <summary>The biggest fall between two checks the wages must survive. This is the one risk setting; 1 keeps all of the wages in cash.</summary>
    public decimal WorstDrop { get; init; } = 0.50m;

    /// <summary>What must be left after that fall, as a multiple of the wages still to pay. The next wage is raised by it too, and a purchase spends the cash divided by it at most.</summary>
    public decimal SafetyLine { get; init; } = 1.02m;

    public int CheckEveryHours { get; init; } = 24;

    /// <summary>Coin is sold as soon as the cash lacks this share of the wages still to pay.</summary>
    public decimal SellBand { get; init; } = 0.01m;

    /// <summary>Coin is bought back only when the cash exceeds the need by this share of the wages still to pay.</summary>
    public decimal RebuyBand { get; init; } = 0.10m;

    /// <summary>The share of an order set aside for its fee and a worse price.</summary>
    public decimal FeeReserve { get; init; } = 0.002m;

    internal void Validate()
    {
        Require(Wage > 0m, "wage", "above 0");
        Require(Months >= 1, "months", "1 or more");
        Require(OpeningShare is >= 0m and < 1m, "openingShare", "0 or more and below 1");
        Require(WorstDrop is > 0m and <= 1m, "worstDrop", "above 0 and at most 1");
        Require(SafetyLine >= 1m, "safetyLine", "1 or more");
        Require(CheckEveryHours is 1 or 2 or 3 or 4 or 6 or 8 or 12 or 24, "checkEveryHours", "a whole number of hours that divides a day");
        Require(SellBand > 0m, "sellBand", "above 0");
        Require(RebuyBand > 0m, "rebuyBand", "above 0");
        Require(FeeReserve is >= 0m and < 0.05m, "feeReserve", "0 or more and below 0.05");
    }

    private static void Require(bool holds, string setting, string rule)
    {
        if (!holds)
        {
            throw new ArgumentException($"PayrollGuard: '{setting}' must be {rule}.");
        }
    }
}
