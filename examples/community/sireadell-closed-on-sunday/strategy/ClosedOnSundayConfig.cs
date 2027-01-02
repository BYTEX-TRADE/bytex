using Bytex.Core.Trading;

namespace Sireadell.ClosedOnSunday;

public sealed record ClosedOnSundayConfig : StrategyConfig
{
    public string Venue { get; init; } = "BINANCE";

    /// <summary>Spot markets by their symbol, like <c>EURUSDT</c>. Each needs candles of one hour. In each the first currency is bought.</summary>
    public required IReadOnlyList<string> Markets { get; init; }

    /// <summary>What is spent in each market every week, in its second currency and before the fee. Never changed by the rule.</summary>
    public required IReadOnlyList<decimal> Amounts { get; init; }

    public Pick Pick { get; init; } = Pick.Rule;

    /// <summary>Moves the whole week by some days, for the control on other weekdays: 0 is the weekend, 1 is Saturday to Tuesday.</summary>
    public int ShiftDays { get; init; }

    /// <summary>Makes both purchases some hours later, for a control. The choice is still made from the same two prices.</summary>
    public int DelayHours { get; init; }

    /// <summary>What is left of a week's amount is not sent when it is below this share of it. Exchanges refuse tiny orders.</summary>
    public decimal MinShare { get; init; } = 0.05m;
}
