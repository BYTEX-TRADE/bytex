using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Trading;

namespace Bytex.Core.Tests.Trading;

// Why: docs/concepts/strategies.md - "SubmitOrder returns immediately; outcomes arrive as events". That holds for an
// order placed from OnStart too, although the outcome can be known before the strategy is running.
public class StrategyStartEventTests
{
    private sealed class StartingStrategy() : ProbeStrategy(new StrategyConfig { StrategyId = TestIds.Strategy })
    {
        public Action<StartingStrategy>? Starting { get; init; }

        public Action<StartingStrategy, OrderDenied>? Denied { get; init; }

        public List<string> Outcomes { get; } = new();

        protected override void OnStart() => Starting?.Invoke(this);

        protected override void OnOrderEvent(OrderEvent e)
        {
            Outcomes.Add($"{e.GetType().Name} {e.ClientOrderId}");
            if (e is OrderDenied denied)
            {
                Denied?.Invoke(this, denied);
            }
        }

        // Finer than the instrument's size step, so the order policy refuses it before it leaves.
        public MarketOrder SubmitRefused() => Send(Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("0.0000001")));

        public T Send<T>(T order) where T : Order
        {
            DoSubmit(order);
            return order;
        }
    }

    [Fact]
    public void An_order_refused_while_the_strategy_is_starting_is_reported_once_it_runs()
    {
        using TradingRuntimeHarness h = new();
        MarketOrder? order = null;
        StartingStrategy strategy = new() { Starting = s => order = s.SubmitRefused() };
        h.TradingRuntime.ModuleHost.AddStrategy(strategy);

        h.TradingRuntime.Start();

        Assert.Equal([$"OrderInitialized {order!.ClientOrderId}", $"OrderDenied {order.ClientOrderId}"], strategy.Outcomes);
    }

    [Fact]
    public void Venue_answers_received_while_starting_arrive_in_order()
    {
        using TradingRuntimeHarness h = new();
        LimitOrder? order = null;
        StartingStrategy strategy = new()
        {
            Starting = s =>
            {
                order = s.Send(s.Factory.Limit(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"), Price.Parse("50000.00")));
                h.Accept(order);
            },
        };
        h.TradingRuntime.ModuleHost.AddStrategy(strategy);

        h.TradingRuntime.Start();

        Assert.Equal(
            [$"OrderInitialized {order!.ClientOrderId}", $"OrderSubmitted {order.ClientOrderId}", $"OrderAccepted {order.ClientOrderId}"],
            strategy.Outcomes);
    }

    [Fact]
    public void An_order_sent_while_handling_a_held_event_does_not_overtake_the_others()
    {
        using TradingRuntimeHarness h = new();
        List<Order> orders = new();
        bool retried = false;
        StartingStrategy strategy = new()
        {
            Starting = s => orders.Add(s.SubmitRefused()),
            Denied = (s, _) =>
            {
                if (!retried)
                {
                    retried = true;
                    orders.Add(s.SubmitRefused());
                }
            },
        };
        h.TradingRuntime.ModuleHost.AddStrategy(strategy);

        h.TradingRuntime.Start();

        Assert.Equal(
            orders.SelectMany(o => new[] { $"OrderInitialized {o.ClientOrderId}", $"OrderDenied {o.ClientOrderId}" }),
            strategy.Outcomes);
        Assert.Equal(2, orders.Count);
    }
}
