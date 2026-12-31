using Floorkeeper.Strategies.Floor;

namespace Floorkeeper.Strategies.Loan;

/// <summary>What the strategy holds and sees at one check. Funding is the sum of the rates of the last 24 hours; a short pays when it is negative.</summary>
public readonly record struct LoanView(
    decimal Coin, decimal Short, decimal SpotClose, decimal PerpClose, decimal Equity, decimal Funding24h, decimal FreeMargin);

/// <summary>What the two markets impose: the loan-to-value at which the coin is liquidated, the order steps, and the margin of a short.</summary>
public readonly record struct LoanMarket(decimal LiquidationLtv, decimal SpotStep, decimal PerpStep, decimal PerpMarginRate);

/// <summary>What to do now, with the numbers behind it. <c>HeldForMargin</c> is the free margin a new short needed and did not find.</summary>
public readonly record struct LoanOrders(
    decimal SellPerp, decimal BuyPerp, decimal SellCoin, decimal Floor, decimal? Cushion, decimal Target, decimal? HeldForMargin);

/// <summary>One check of the loan: how much of the perpetual to sell or buy back, and how much coin to sell.</summary>
public static class LoanPlan
{
    public static LoanOrders Decide(in LoanView view, LoanGuardConfig rules, in LoanMarket market)
    {
        decimal value = view.Coin * view.SpotClose;
        decimal owed = value - view.Equity;
        decimal floor = owed / market.LiquidationLtv;
        decimal? cushion = owed > 0m ? value / floor : null;

        // Below the safety line even a short on the whole coin is not enough. It would also fix what the loan is worth, while the lender's
        // margin grows with the price: the next rise would end the loan.
        bool noShort = rules.MaxFundingPerDay == 0m || -view.Funding24h > rules.MaxFundingPerDay || cushion < rules.SafetyLine;
        decimal target = cushion is null || noShort
            ? 0m
            : Math.Min(FloorRule.HedgeShare(cushion.Value, rules.WorstDrop, rules.SafetyLine) * floor / view.PerpClose, view.Coin);
        decimal gap = target - view.Short;

        decimal sellPerp = 0m;
        decimal buyPerp = 0m;
        decimal? heldForMargin = null;
        if (gap > 0m && gap * view.PerpClose > rules.AddBand * floor)
        {
            decimal quantity = Math.Min(FloorRule.RoundUp(gap, market.PerpStep), FloorRule.RoundDown(view.Coin, market.PerpStep) - view.Short);
            decimal needed = 2m * quantity * view.PerpClose * market.PerpMarginRate;
            if (quantity > 0m && view.FreeMargin < needed)
            {
                heldForMargin = needed;
            }
            else
            {
                sellPerp = Math.Max(quantity, 0m);
            }
        }
        else if (view.Short > 0m && (noShort || owed <= 0m || view.Coin == 0m))
        {
            buyPerp = view.Short;
        }
        else if (-gap * view.PerpClose > rules.TrimBand * floor)
        {
            buyPerp = target == 0m ? view.Short : FloorRule.RoundDown(-gap, market.PerpStep);
        }

        decimal sellCoin = 0m;
        if (owed > 0m && (noShort || heldForMargin is not null))
        {
            // Selling coin repays the loan, so it lowers the floor as well as the value that can fall.
            decimal kept = (view.Short - buyPerp) * view.PerpClose;
            decimal afterDrop = 1m - rules.WorstDrop;
            decimal repay = Math.Clamp(
                ((rules.SafetyLine * floor) - (value * afterDrop) - (kept * rules.WorstDrop)) / ((rules.SafetyLine / market.LiquidationLtv) - afterDrop),
                0m,
                value);
            if (repay > rules.AddBand * floor)
            {
                sellCoin = Math.Min(FloorRule.RoundUp(repay / view.SpotClose, market.SpotStep), view.Coin);
            }
        }

        return new LoanOrders(sellPerp, buyPerp, sellCoin, floor, cushion, target, heldForMargin);
    }
}
