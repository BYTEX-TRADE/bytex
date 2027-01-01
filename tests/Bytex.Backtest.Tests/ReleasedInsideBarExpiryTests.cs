using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Orders;

namespace Bytex.Backtest.Tests;

// A time-aggregated bar covers the interval ending at its stamp, so an order whose session ends at that stamp is still
// alive while the bar is replayed, however late in the bar it reaches the book.
public sealed class ReleasedInsideBarExpiryTests
{
    private const long Day = 86_400_000;

    [Theory]
    [InlineData(TimeInForce.Day)]
    [InlineData(TimeInForce.Gtd)]
    public void Bracket_exits_released_inside_the_last_bar_of_their_session_still_trade_in_it(TimeInForce tif)
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? bracket = null;
        var candle = Scripted.Bar(sim.Instrument, 2 * Day, 100m, 105m, 90m, 92m) with
        {
            CandleSeries = new CandleSeries(sim.Id, new SamplingRule(1, SamplingMethod.Day, PriceType.Last)),
        };
        sim.Engine.AddData([candle]);
        sim.Quote(Day, 100m, 100.1m)
            .At(Day + 100, s =>
            {
                bracket = s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95m), sim.Px(110m), sim.Px(99m),
                    entryType: OrderType.Limit, timeInForce: tif, expireTime: tif == TimeInForce.Gtd ? Scripted.Ms(2 * Day) : null);
                s.SubmitList(bracket);
            })
            .Run();

        Assert.Equal(OrderStatus.Filled, bracket!.First.Status);
        Assert.Equal(OrderStatus.Filled, bracket.Orders[1].Status);
        Assert.Equal(OrderStatus.Canceled, bracket.Orders[2].Status);
    }

    [Fact]
    public void An_order_amended_inside_the_last_bar_of_its_life_still_trades_in_it()
    {
        using SimHarness sim = SimHarness.Spot();
        Order? buy = null;
        Order? sell = null;
        var candle = Scripted.Bar(sim.Instrument, 2 * Day, 100m, 105m, 97m, 101m) with
        {
            CandleSeries = new CandleSeries(sim.Id, new SamplingRule(1, SamplingMethod.Day, PriceType.Last)),
        };
        sim.Engine.AddData([candle]);
        sim.Strategy.FillHandler = (s, fill) =>
        {
            if (fill.ClientOrderId == buy!.ClientOrderId)
            {
                s.Modify(sell!, price: sim.Px(103m));
            }
        };
        sim.Quote(Day, 100m, 100.1m)
            .At(Day + 100, s =>
            {
                sell = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(110m), TimeInForce.Gtd, Scripted.Ms(2 * Day)));
                buy = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99m)));
            })
            .Run();

        Assert.Equal(OrderStatus.Filled, sell!.Status);
        Assert.Equal(103m, sell.AvgPx);
    }
}
