using Bytex.Backtest;
using Bytex.Core.Model.Positions;

namespace Kangmochi.PathGuardedBracket;

/// <summary>
/// Custom BYTEX <see cref="IPerformanceStatistic"/> figures quantifying intrabar fragility and fee drag.
/// </summary>
public static class PathFragilityStatistics
{
    public static IReadOnlyList<IPerformanceStatistic> All(TimeSpan barDuration) =>
    [
        new PerformanceStatistic("CommissionDragPct", input =>
            input.StartingBalance <= 0m
                ? null
                : Math.Round(input.Built.TotalCommissions / input.StartingBalance * 100m, 4)),

        new PerformanceStatistic("SameBarExitPct", input =>
        {
            List<Position> closed = input.Closed.ToList();
            if (closed.Count == 0)
            {
                return null;
            }

            int sameBar = closed.Count(p => p.Duration is { } d && d < barDuration);
            return Math.Round((decimal)sameBar / closed.Count * 100m, 2);
        }),

        new PerformanceStatistic("WorstTradeReturnPct", input =>
        {
            List<Position> closed = input.Closed.ToList();
            if (closed.Count == 0)
            {
                return null;
            }

            return Math.Round(closed.Min(p => p.RealizedReturn) * 100m, 4);
        }),

        new PerformanceStatistic("NetToFeeRatio", input =>
            input.Built.TotalCommissions <= 0m
                ? null
                : Math.Round(input.Built.TotalPnl / input.Built.TotalCommissions, 4)),

        new PerformanceStatistic("TurnoverMultiple", input =>
        {
            if (input.StartingBalance <= 0m)
            {
                return null;
            }

            List<Position> closed = input.Closed.ToList();
            if (closed.Count == 0)
            {
                return 0m;
            }

            decimal totalNotional = closed.Sum(p =>
            {
                decimal openNotional = p.PeakQuantity.Value * p.AvgPxOpen;
                decimal closeNotional = p.PeakQuantity.Value * (p.AvgPxClose ?? p.AvgPxOpen);
                return openNotional + closeNotional;
            });

            return Math.Round(totalNotional / input.StartingBalance, 4);
        }),
    ];
}
