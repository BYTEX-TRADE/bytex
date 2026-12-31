using Floorkeeper.Strategies.Floor;

namespace Floorkeeper.Strategies.Payroll;

/// <summary>What the strategy holds and sees at one check. The wages left are above zero.</summary>
public readonly record struct PayrollView(decimal Coin, decimal Close, decimal Cash, decimal WagesLeft, decimal DueWithin48Hours);

/// <summary>What to do now, with the numbers behind it. An order above zero buys coin, one below zero sells it.</summary>
public readonly record struct PayrollOrder(decimal Order, decimal Needed, decimal? Cushion);

/// <summary>One check of the treasury: how much coin to sell for the wages, or to buy back.</summary>
public static class PayrollPlan
{
    public static PayrollOrder Decide(in PayrollView view, PayrollGuardConfig rules, decimal step)
    {
        // A sale can fill below its price, so the next wage is raised two days ahead with a little on top, and the next check tops it up.
        decimal? cushion = null;
        decimal needed = view.DueWithin48Hours * rules.SafetyLine;
        if (rules.Guard)
        {
            cushion = ((view.Coin * view.Close * (1m - rules.FeeReserve)) + view.Cash) / view.WagesLeft;
            needed = Math.Max(FloorRule.HedgeShare(cushion.Value, rules.WorstDrop, rules.SafetyLine) * view.WagesLeft, needed);
        }

        // Small gaps are left alone, but not close to a payday, and not below zero: then something has not been paid in full.
        decimal gap = needed - view.Cash;
        decimal ignored = view.DueWithin48Hours == 0m && view.Cash >= 0m ? rules.SellBand * view.WagesLeft : 0m;
        decimal order = 0m;
        if (gap > ignored)
        {
            order = -Math.Min(FloorRule.RoundUp(gap / (view.Close * (1m - rules.FeeReserve)), step), FloorRule.RoundDown(view.Coin, step));
        }
        else if (rules.Guard && view.DueWithin48Hours == 0m && -gap > rules.RebuyBand * view.WagesLeft)
        {
            // A purchase can fill above its price as well, and a venue refuses one that the cash does not cover.
            order = FloorRule.RoundDown(Math.Min(-gap, view.Cash / rules.SafetyLine) / (view.Close * (1m + rules.FeeReserve)), step);
        }

        return new PayrollOrder(order, needed, cushion);
    }
}
