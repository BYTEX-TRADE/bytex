using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Timing;
using Bytex.Live.Sandbox;

namespace Bytex.Live.Tests.Sandbox;

public sealed partial class SandboxExecutionClientTests
{
    [Theory]
    [InlineData(TimeInForce.AtTheClose)]
    [InlineData(TimeInForce.AtTheOpen)]
    public async Task A_paper_bell_order_fills_on_the_bar_of_an_interval_that_also_had_quotes(TimeInForce bell)
    {
        // A limit-on-close order waits for the bell, and only a time bar rings it. A bar whose interval
        // also carried quotes is not walked for resting prices again, but its bell still has to ring.
        using Harness h = new(new SandboxExecutionClientConfig { Venue = "BINANCE", StartingBalances = ["100000 USDT"], MatchAgainstBook = false });
        await h.ConnectAsync();
        CandleSeries series = new(h.Instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        h.Quote(99.50m, 100.50m, 1);
        LimitOrder order = h.Strategy.Orders.Limit(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(0.5m), h.Instrument.MakePrice(101m), bell);
        h.Strategy.Submit(order);
        Assert.Equal(OrderStatus.Accepted, order.Status);
        h.Quote(99.50m, 100.50m, 2);

        UnixNanos time = _t0.Add(TimeSpan.FromMinutes(1));
        h.Clock.SetTime(time);
        h.TradingRuntime.MarketDataService.OnData(new Bar(series,
            h.Instrument.MakePrice(100m), h.Instrument.MakePrice(101m), h.Instrument.MakePrice(99m),
            h.Instrument.MakePrice(100m), h.Instrument.MakeQuantity(5m), time, time));

        Assert.Equal(OrderStatus.Filled, order.Status);
        Assert.Equal(100.50m, Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>()).LastPx.Value);
    }
}
