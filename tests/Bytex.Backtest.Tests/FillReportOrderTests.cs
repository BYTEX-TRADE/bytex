using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Orders;

namespace Bytex.Backtest.Tests;

public sealed class FillReportOrderTests
{
    [Theory]
    [InlineData(BarExecutionMode.HighFirst, PositionSide.Short)]
    [InlineData(BarExecutionMode.LowFirst, PositionSide.Long)]
    public void Fills_from_one_bar_follow_the_price_path(BarExecutionMode mode, PositionSide entry)
    {
        // Submit the buy first in both runs. A move from 100 to 110 reaches the sell at 105 first.
        // A move from 100 to 90 reaches the buy at 95 first. Both fills have the bar's timestamp.
        using SimHarness sim = SimHarness.Perp(new SimOptions { BarExecution = mode });
        LimitOrder? buy = null;
        LimitOrder? sell = null;
        sim.Bar(60_000, 100.00m, 100.00m, 100.00m, 100.00m)
            .At(90_000, s =>
            {
                buy = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95.00m)));
                sell = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(105.00m)));
            })
            .Bar(120_000, 100.00m, 110.00m, 90.00m, 100.00m)
            .Run();

        Assert.Equal(OrderStatus.Filled, buy!.Status);
        Assert.Equal(OrderStatus.Filled, sell!.Status);
        Assert.Equal(sim.SingleFill(buy).EventTime, sim.SingleFill(sell).EventTime);

        Assert.Equal(entry, Assert.Single(sim.Positions).EntrySide);

        BacktestResult result = sim.Engine.GetResult();
        var bought = (buy.ClientOrderId, OrderSide.Buy, sim.Px(95.00m));
        var sold = (sell.ClientOrderId, OrderSide.Sell, sim.Px(105.00m));
        Assert.Equal(
            entry == PositionSide.Short ? new[] { sold, bought } : new[] { bought, sold },
            result.Fills.Select(f => (f.ClientOrderId, f.Side, f.LastPx)));

        string[] lines = ReportWriter.ToCsv(result.Fills).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(entry == PositionSide.Short ? "Sell" : "Buy", lines[1].Split(',')[4]);
    }
}
