using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Trading;

namespace Bytex.Core.Tests.Trading;

// Why: R5.8 - the OrderSchedule contract ships in the release: parent orders carrying the algorithm id are
// routed to it, children are spawned as "{parent}-E{n}" and their events come back to the algorithm.
public class OrderScheduleTests
{
    /// <summary>Splits every parent into a 40% market child and a 60% limit child.</summary>
    private sealed class SplitAlgorithm : OrderSchedule
    {
        public SplitAlgorithm(OrderScheduleConfig? config = null)
            : base(config)
        {
        }

        public List<Order> Children { get; } = new();

        public string SpawnIdentifier(Order parent) => SpawnMarket(parent, parent.Quantity).ClientOrderId.Value;

        public List<OrderEvent> Events { get; } = new();

        public bool Throw { get; set; }

        protected override void OnOrder(Order order)
        {
            if (Throw)
            {
                throw new InvalidOperationException("algorithm failed");
            }

            MarketOrder first = SpawnMarket(order, new Quantity(order.Quantity.Value * 0.4m, order.Quantity.Precision), TimeInForce.Ioc);
            LimitOrder second = SpawnLimit(order, new Quantity(order.Quantity.Value * 0.6m, order.Quantity.Precision), Price.Parse("49900.00"), postOnly: true, tags: ["PASSIVE"]);
            Children.Add(first);
            Children.Add(second);
            SubmitOrder(first);
            SubmitOrder(second);
        }

        protected override void OnOrderEvent(OrderEvent e) => Events.Add(e);

        public void Amend(Order child, Price price) => ModifyOrder(child, price: price);

        public void Pull(Order child) => CancelOrder(child);
    }

    private sealed class Fixture : IDisposable
    {
        public Fixture()
        {
            Harness = new TradingRuntimeHarness();
            Algorithm = new SplitAlgorithm();
            Harness.TradingRuntime.ModuleHost.AddOrderSchedule(Algorithm);
            Strategy = Harness.StartWithStrategy();
        }

        public TradingRuntimeHarness Harness { get; }

        public ProbeStrategy Strategy { get; }

        public SplitAlgorithm Algorithm { get; }

        public void Dispose() => Harness.Dispose();
    }

    private static MarketOrder SubmitParent(ProbeStrategy strategy, string quantity = "1.000")
    {
        MarketOrder parent = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse(quantity), orderScheduleId: new OrderScheduleId("SplitAlgorithm"), tags: ["ALGO"]);
        strategy.DoSubmit(parent);
        return parent;
    }

    [Fact]
    public void Algorithm_id_defaults_to_the_type_name_and_can_be_configured()
    {
        SplitAlgorithm configured = new(new OrderScheduleConfig { OrderScheduleId = new OrderScheduleId("TWAP") });

        Assert.Equal("SplitAlgorithm", new SplitAlgorithm().OrderScheduleId.Value);
        Assert.Equal("TWAP", configured.OrderScheduleId.Value);
        Assert.Equal("TWAP", configured.RuntimeModuleId.Value);
    }

    [Fact]
    public void Parent_order_goes_to_the_algorithm_and_only_its_children_reach_the_venue()
    {
        using Fixture f = new();
        (TradingRuntimeHarness h, ProbeStrategy strategy, SplitAlgorithm algorithm) = (f.Harness, f.Strategy, f.Algorithm);

        MarketOrder parent = SubmitParent(strategy);

        Assert.Equal(algorithm.Children.Select(c => c.ClientOrderId), h.Client.Received<SubmitOrder>().Select(c => c.Order.ClientOrderId));
        Assert.DoesNotContain(h.Client.Received<SubmitOrder>(), c => c.Order.ClientOrderId == parent.ClientOrderId);
    }

    [Fact]
    public void Children_are_numbered_after_their_parent_and_inherit_its_identity()
    {
        using Fixture f = new();
        (TradingRuntimeHarness h, ProbeStrategy strategy, SplitAlgorithm algorithm) = (f.Harness, f.Strategy, f.Algorithm);

        MarketOrder parent = SubmitParent(strategy);

        Order market = algorithm.Children[0];
        Order limit = algorithm.Children[1];
        Assert.Equal($"{parent.ClientOrderId}-E1", market.ClientOrderId.Value);
        Assert.Equal($"{parent.ClientOrderId}-E2", limit.ClientOrderId.Value);
        Assert.All(algorithm.Children, c =>
        {
            Assert.Equal(parent.ClientOrderId, c.ExecSpawnId);
            Assert.Equal(new OrderScheduleId("SplitAlgorithm"), c.OrderScheduleId);
            Assert.Equal((parent.StrategyId, parent.MarketKey, parent.Side), (c.StrategyId, c.MarketKey, c.Side));
        });

        // 40% and 60% of 1.000
        Assert.Equal((Quantity.Parse("0.400"), TimeInForce.Ioc), (market.Quantity, market.TimeInForce));
        Assert.Equal(["ALGO"], market.Tags); // inherited from the parent
        Assert.Equal((Quantity.Parse("0.600"), Price.Parse("49900.00")), (limit.Quantity, limit.Price!.Value));
        Assert.True(limit.IsPostOnly);
        Assert.Equal(["PASSIVE"], limit.Tags);
        Assert.Equal(2, h.Cache.OrdersForExecSpawn(parent.ClientOrderId).Count);
    }

    [Fact]
    public void Spawn_numbering_is_per_parent()
    {
        using Fixture f = new();
        (TradingRuntimeHarness h, ProbeStrategy strategy, SplitAlgorithm algorithm) = (f.Harness, f.Strategy, f.Algorithm);

        MarketOrder first = SubmitParent(strategy);
        MarketOrder second = SubmitParent(strategy);

        Assert.Equal(
            [$"{first.ClientOrderId}-E1", $"{first.ClientOrderId}-E2", $"{second.ClientOrderId}-E1", $"{second.ClientOrderId}-E2"],
            algorithm.Children.Select(c => c.ClientOrderId.Value));
    }

    [Fact]
    public void Events_of_child_orders_come_back_to_the_algorithm_and_other_orders_do_not()
    {
        using Fixture f = new();
        (TradingRuntimeHarness h, ProbeStrategy strategy, SplitAlgorithm algorithm) = (f.Harness, f.Strategy, f.Algorithm);
        SubmitParent(strategy);
        LimitOrder unrelated = strategy.Factory.Limit(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"), Price.Parse("40000.00"));
        strategy.DoSubmit(unrelated);

        h.Accept(algorithm.Children[1]);
        h.Accept(unrelated);

        Assert.Equal(["OrderSubmitted", "OrderAccepted"], algorithm.Events.Select(e => e.GetType().Name));
        Assert.All(algorithm.Events, e => Assert.Equal(algorithm.Children[1].ClientOrderId, e.ClientOrderId));
    }

    [Fact]
    public void Algorithm_can_modify_and_cancel_its_children_through_the_order_policy()
    {
        using Fixture f = new();
        (TradingRuntimeHarness h, ProbeStrategy strategy, SplitAlgorithm algorithm) = (f.Harness, f.Strategy, f.Algorithm);
        SubmitParent(strategy);
        Order child = algorithm.Children[1];
        h.Accept(child);

        algorithm.Amend(child, Price.Parse("49950.00"));
        algorithm.Pull(child);

        Assert.Equal(Price.Parse("49950.00"), Assert.Single(h.Client.Received<ModifyOrder>()).Price);
        Assert.Equal(child.ClientOrderId, Assert.Single(h.Client.Received<CancelOrder>()).ClientOrderId);
    }

    [Fact]
    public void Failing_algorithm_is_faulted_without_affecting_the_strategy_or_the_tradingRuntime()
    {
        using Fixture f = new();
        (TradingRuntimeHarness h, ProbeStrategy strategy, SplitAlgorithm algorithm) = (f.Harness, f.Strategy, f.Algorithm);
        algorithm.Throw = true;

        SubmitParent(strategy);

        Assert.Equal(ComponentState.Faulted, algorithm.State);
        Assert.Equal(ComponentState.Running, strategy.State);
        Assert.True(h.TradingRuntime.IsRunning);
        Assert.Empty(h.Client.Commands);
    }

    [Fact]
    public void Order_list_with_the_algorithm_id_hands_every_order_to_the_algorithm()
    {
        using Fixture f = new();
        (TradingRuntimeHarness h, SplitAlgorithm algorithm) = (f.Harness, f.Algorithm);
        MarketOrder a = MarketOrder.Create(TestOrders.Params("O-A", TestIds.BtcUsdt, OrderSide.Buy, "1.000"));
        MarketOrder b = MarketOrder.Create(TestOrders.Params("O-B", TestIds.BtcUsdt, OrderSide.Buy, "2.000"));
        h.Cache.AddOrder(a);
        h.Cache.AddOrder(b);
        OrderList list = new(new OrderListId("OL-1"), [a, b]);

        algorithm.HandleCommand(new SubmitOrderList(TestIds.ModuleHost, TestIds.Strategy, list, null, algorithm.OrderScheduleId, null, Guid.NewGuid(), TestOrders.T0));

        Assert.Equal(["O-A-E1", "O-A-E2", "O-B-E1", "O-B-E2"], algorithm.Children.Select(c => c.ClientOrderId.Value));
    }

    [Fact]
    public void Spawned_orders_and_amendments_keep_the_requested_client()
    {
        using TradingRuntimeHarness h = new();
        RecordingExecutionClient second = new(h.TradingRuntime.Services, TestIds.Binance, clientId: "BINANCE-ALT");
        h.TradingRuntime.AddExecutionClient(second);
        SplitAlgorithm algorithm = new();
        h.TradingRuntime.ModuleHost.AddOrderSchedule(algorithm);
        var strategy = h.StartWithStrategy();
        var parent = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"), orderScheduleId: algorithm.OrderScheduleId);
        strategy.DoSubmit(parent, clientId: second.ClientId);
        Assert.Equal(2, second.Received<SubmitOrder>().Count());
        var limit = algorithm.Children[1];
        second.EmitSubmitted(limit);
        second.EmitAccepted(limit, "V2");
        algorithm.Amend(limit, Price.Parse("49950.00"));
        algorithm.Pull(limit);
        Assert.Single(second.Received<ModifyOrder>());
        Assert.Single(second.Received<CancelOrder>());
        Assert.Empty(h.Client.Commands);
    }

    [Fact]
    public void Spawn_numbers_restart_when_the_schedule_is_reset()
    {
        using Fixture f = new();
        var parent = MarketOrder.Create(TestOrders.Params("P", TestIds.BtcUsdt, OrderSide.Buy, "1.000"));
        Assert.Equal("P-E1", f.Algorithm.SpawnIdentifier(parent));
        f.Algorithm.Stop();
        f.Algorithm.Reset();
        f.Algorithm.Start();
        Assert.Equal("P-E1", f.Algorithm.SpawnIdentifier(parent));
    }

    [Fact]
    public void Reset_discards_pending_pieces_and_their_timers()
    {
        using TradingRuntimeHarness h = new();
        TwapSchedule schedule = new();
        h.TradingRuntime.ModuleHost.AddOrderSchedule(schedule);
        var strategy = h.StartWithStrategy();
        strategy.DoSubmit(strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"), orderScheduleId: schedule.OrderScheduleId));
        Assert.Single(schedule.Working);
        schedule.Stop();
        schedule.Reset();
        Assert.Empty(schedule.Working);
        Assert.DoesNotContain(h.Clock.TimerNames, name => name.Contains("twap-", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, "0.019", 10)]
    [InlineData(true, "10.01", 3)]
    public void Paced_orders_keep_their_units_and_distribute_indivisible_lots(bool quote, string total, int expected)
    {
        using TradingRuntimeHarness h = new();
        if (quote)
        {
            h.Cache.AddInstrument(TestInstruments.BtcUsdt(minNotional: new Money(3m, Currencies.USDT)));
        }

        TwapSchedule schedule = new(new TwapScheduleConfig { Horizon = TimeSpan.FromSeconds(10), Interval = TimeSpan.FromSeconds(1) });
        h.TradingRuntime.ModuleHost.AddOrderSchedule(schedule);
        var strategy = h.StartWithStrategy();
        var parent = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse(total),
            quoteQuantity: quote, orderScheduleId: schedule.OrderScheduleId);
        strategy.DoSubmit(parent);
        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(11));
        var slices = h.Cache.OrdersForExecSpawn(parent.ClientOrderId);
        Assert.Equal(expected, slices.Count);
        Assert.Equal(parent.Quantity.Value, slices.Sum(o => o.Quantity.Value));
        Assert.All(slices, slice =>
        {
            Assert.Equal(quote, slice.IsQuoteQuantity);
            Assert.Equal(parent.Quantity.Precision, slice.Quantity.Precision);
            Assert.InRange(slice.Quantity.Value, quote ? 3.33m : .001m, quote ? 3.34m : .002m);
        });
    }

    [Fact]
    public void Scheduled_bracket_works_only_the_entry_in_slices_and_releases_each_exit_once()
    {
        using TradingRuntimeHarness h = new();
        TwapSchedule schedule = new(new TwapScheduleConfig { Horizon = TimeSpan.FromSeconds(2), Interval = TimeSpan.FromSeconds(1) });
        h.TradingRuntime.ModuleHost.AddOrderSchedule(schedule);
        var strategy = h.StartWithStrategy();
        OrderList bracket = strategy.Factory.BracketOrder(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"),
            Price.Parse("45000.00"), Price.Parse("52000.00"), entryOrderScheduleId: schedule.OrderScheduleId);
        strategy.DoSubmitList(bracket);

        Order first = Assert.Single(h.Client.Received<SubmitOrder>()).Order;
        Assert.Equal(bracket.First.ClientOrderId, first.ExecSpawnId);
        Assert.Equal(.5m, first.Quantity.Value);
        h.Accept(first);
        h.Client.EmitFilled(first, "T1", "0.500", "50000.00");
        Assert.All(bracket.Orders.Skip(1), exit =>
        {
            SubmitOrder command = Assert.Single(h.Client.Received<SubmitOrder>(), c => c.Order == exit);
            Assert.Null(command.OrderScheduleId);
            Assert.Equal(first.PositionId, command.PositionId);
        });
        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(2));
        Order second = h.Cache.OrdersForExecSpawn(bracket.First.ClientOrderId).Single(o => o != first);
        h.Accept(second);
        h.Client.EmitFilled(second, "T2", "0.500", "50000.00");
        Assert.Equal(4, h.Client.Received<SubmitOrder>().Count());
    }

    [Theory]
    [InlineData("0.001", "0.001", "0.001", 1)]
    [InlineData("0.003", "0.001", "0.001", 3)]
    [InlineData("2147483.648", "0.001", "0.001", 10)]
    [InlineData("0.012", "0.004", "0.003", 2)]
    public void Lots_are_bounded_by_available_steps_and_released_after_the_last_slice(string total, string minimum, string step, int count)
    {
        using TradingRuntimeHarness h = new();
        var min = Quantity.Parse(minimum);
        var increment = Quantity.Parse(step);
        h.Cache.AddInstrument(TestInstruments.BtcUsdt(minQuantity: min, sizeIncrement: increment.Value));
        TwapSchedule schedule = new(new TwapScheduleConfig { Horizon = TimeSpan.FromSeconds(10), Interval = TimeSpan.FromSeconds(1) });
        h.TradingRuntime.ModuleHost.AddOrderSchedule(schedule);
        var strategy = h.StartWithStrategy();
        var order = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse(total), orderScheduleId: schedule.OrderScheduleId);
        strategy.DoSubmit(order);
        if (count == 1)
        {
            Assert.Empty(schedule.Working);
        }

        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(11));
        Assert.True(schedule.IsRunning);
        Assert.Empty(schedule.Working);
        var slices = h.Cache.OrdersForExecSpawn(order.ClientOrderId);
        Assert.Equal(count, slices.Count);
        Assert.Equal(order.Quantity.Value, slices.Sum(x => x.Quantity.Value));
        Assert.All(slices, x =>
        {
            Assert.True(x.Quantity.Value >= min.Value);
            Assert.Equal(0m, x.Quantity.Value % increment.Value);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Child_ids_follow_the_owning_strategy_separator_rule(bool useHyphens)
    {
        using TradingRuntimeHarness h = new();
        SplitAlgorithm split = new();
        h.TradingRuntime.ModuleHost.AddOrderSchedule(split);
        var strategy = h.StartWithStrategy(new StrategyConfig { StrategyId = TestIds.Strategy, UseHyphensInClientOrderIds = useHyphens });
        var parent = SubmitParent(strategy);
        string prefix = parent.ClientOrderId.Value + (useHyphens ? "-E" : "E");
        Assert.Equal([prefix + "1", prefix + "2"], split.Children.Select(x => x.ClientOrderId.Value));
        Assert.All(split.Children, x => Assert.Equal(parent.ClientOrderId, x.ExecSpawnId));
    }

    [Fact]
    public void The_second_slice_keeps_the_format_after_removing_the_originating_strategy()
    {
        using TradingRuntimeHarness h = new();
        TwapSchedule schedule = new(new TwapScheduleConfig { Horizon = TimeSpan.FromSeconds(2), Interval = TimeSpan.FromSeconds(1) });
        var host = h.TradingRuntime.ModuleHost;
        host.AddOrderSchedule(schedule);
        var strategy = h.StartWithStrategy(new StrategyConfig { StrategyId = TestIds.Strategy, UseHyphensInClientOrderIds = false });
        var order = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"), orderScheduleId: schedule.OrderScheduleId);
        strategy.DoSubmit(order);
        strategy.Stop();
        Assert.True(host.RemoveStrategy(strategy.StrategyId));
        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(2));
        var prefix = order.ClientOrderId.Value + "E";
        Assert.Equal([prefix + "1", prefix + "2"], h.Client.Received<SubmitOrder>().Select(x => x.Order.ClientOrderId.Value));
    }

    [Fact]
    public void Scheduled_bracket_sizes_exits_to_filled_entry_quantity_and_grows_them_with_later_slices()
    {
        using TradingRuntimeHarness h = new();
        TwapSchedule schedule = new(new TwapScheduleConfig { Horizon = TimeSpan.FromSeconds(3), Interval = TimeSpan.FromSeconds(1) });
        h.TradingRuntime.ModuleHost.AddOrderSchedule(schedule);
        var strategy = h.StartWithStrategy();
        OrderList bracket = strategy.Factory.BracketOrder(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.500"),
            Price.Parse("45000.00"), Price.Parse("52000.00"), entryOrderScheduleId: schedule.OrderScheduleId);
        strategy.DoSubmitList(bracket);

        Order slice1 = Assert.Single(h.Client.Received<SubmitOrder>()).Order;
        h.Accept(slice1);
        h.Client.EmitFilled(slice1, "T1", "0.500", "50000.00");

        Order stopLoss = bracket.Orders[1];
        Order takeProfit = bracket.Orders[2];
        Assert.Equal(0.5m, stopLoss.Quantity.Value);
        Assert.Equal(0.5m, takeProfit.Quantity.Value);
        h.Accept(stopLoss);
        h.Accept(takeProfit);

        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(1));
        Order slice2 = h.Client.Received<SubmitOrder>().Select(s => s.Order).Single(o => o.ClientOrderId.Value.EndsWith("E2", StringComparison.Ordinal));
        h.Accept(slice2);
        h.Client.EmitFilled(slice2, "T2", "0.500", "50100.00");

        var afterSlice2 = h.Client.Received<ModifyOrder>().ToList();
        Assert.Equal(2, afterSlice2.Count);
        Assert.All(afterSlice2, m => Assert.Equal(1.0m, m.Quantity!.Value.Value));
        h.TradingRuntime.OrderCoordinator.Process(new OrderUpdated(stopLoss.ModuleHostId, stopLoss.StrategyId, stopLoss.MarketKey,
            stopLoss.ClientOrderId, stopLoss.VenueOrderId, stopLoss.AccountId, Quantity.Parse("1.000"), stopLoss.Price, stopLoss.TriggerPrice,
            Guid.NewGuid(), h.Clock.Timestamp, h.Clock.Timestamp));
        h.TradingRuntime.OrderCoordinator.Process(new OrderUpdated(takeProfit.ModuleHostId, takeProfit.StrategyId, takeProfit.MarketKey,
            takeProfit.ClientOrderId, takeProfit.VenueOrderId, takeProfit.AccountId, Quantity.Parse("1.000"), takeProfit.Price, takeProfit.TriggerPrice,
            Guid.NewGuid(), h.Clock.Timestamp, h.Clock.Timestamp));

        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(2));
        Order slice3 = h.Client.Received<SubmitOrder>().Select(s => s.Order).Single(o => o.ClientOrderId.Value.EndsWith("E3", StringComparison.Ordinal));
        h.Accept(slice3);
        h.Client.EmitFilled(slice3, "T3", "0.500", "50200.00");

        var afterSlice3 = h.Client.Received<ModifyOrder>().Skip(2).ToList();
        Assert.Equal(2, afterSlice3.Count);
        Assert.All(afterSlice3, m => Assert.Equal(1.5m, m.Quantity!.Value.Value));
    }

    [Fact]
    public void Scheduled_bracket_caps_exit_growth_when_a_sibling_exit_has_already_partially_filled()
    {
        using TradingRuntimeHarness h = new();
        TwapSchedule schedule = new(new TwapScheduleConfig { Horizon = TimeSpan.FromSeconds(3), Interval = TimeSpan.FromSeconds(1) });
        h.TradingRuntime.ModuleHost.AddOrderSchedule(schedule);
        var strategy = h.StartWithStrategy();
        OrderList bracket = strategy.Factory.BracketOrder(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.500"),
            Price.Parse("45000.00"), Price.Parse("52000.00"), entryOrderScheduleId: schedule.OrderScheduleId);
        strategy.DoSubmitList(bracket);

        Order slice1 = Assert.Single(h.Client.Received<SubmitOrder>()).Order;
        h.Accept(slice1);
        h.Client.EmitFilled(slice1, "T1", "0.500", "50000.00");

        Order stopLoss = bracket.Orders[1];
        Order takeProfit = bracket.Orders[2];
        h.Accept(stopLoss);
        h.Accept(takeProfit);
        h.Client.EmitFilled(takeProfit, "TP1", "0.200", "52000.00");

        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(1));
        Order slice2 = h.Client.Received<SubmitOrder>().Select(s => s.Order).Single(o => o.ClientOrderId.Value.EndsWith("E2", StringComparison.Ordinal));
        h.Accept(slice2);
        h.Client.EmitFilled(slice2, "T2", "0.500", "50100.00");

        var modifies = h.Client.Received<ModifyOrder>().ToDictionary(m => m.ClientOrderId, m => m.Quantity!.Value.Value);
        Assert.Equal(0.8m, modifies[stopLoss.ClientOrderId]);
        Assert.Equal(1.0m, modifies[takeProfit.ClientOrderId]);
    }

    [Fact]
    public void Scheduled_bracket_leaves_reduce_only_exits_unchanged_when_first_slice_fills_whole_parent()
    {
        using TradingRuntimeHarness h = new();
        TwapSchedule schedule = new(new TwapScheduleConfig { Horizon = TimeSpan.FromSeconds(1), Interval = TimeSpan.FromSeconds(1) });
        h.TradingRuntime.ModuleHost.AddOrderSchedule(schedule);
        var strategy = h.StartWithStrategy();
        OrderList bracket = strategy.Factory.BracketOrder(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"),
            Price.Parse("45000.00"), Price.Parse("52000.00"), entryOrderScheduleId: schedule.OrderScheduleId);
        strategy.DoSubmitList(bracket);

        Order slice1 = Assert.Single(h.Client.Received<SubmitOrder>()).Order;
        h.Accept(slice1);
        h.Client.EmitFilled(slice1, "T1", "1.000", "50000.00");

        Assert.Equal(1.0m, bracket.Orders[1].Quantity.Value);
        Assert.Equal(1.0m, bracket.Orders[2].Quantity.Value);
        Assert.Empty(h.Client.Received<ModifyOrder>());
    }

    [Fact]
    public void Scheduled_bracket_resyncs_exit_growth_after_pending_update_completes_when_later_slice_fills_in_flight()
    {
        using TradingRuntimeHarness h = new();
        TwapSchedule schedule = new(new TwapScheduleConfig { Horizon = TimeSpan.FromSeconds(3), Interval = TimeSpan.FromSeconds(1) });
        h.TradingRuntime.ModuleHost.AddOrderSchedule(schedule);
        var strategy = h.StartWithStrategy();
        OrderList bracket = strategy.Factory.BracketOrder(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.500"),
            Price.Parse("45000.00"), Price.Parse("52000.00"), entryOrderScheduleId: schedule.OrderScheduleId);
        strategy.DoSubmitList(bracket);

        Order slice1 = Assert.Single(h.Client.Received<SubmitOrder>()).Order;
        h.Accept(slice1);
        h.Client.EmitFilled(slice1, "T1", "0.500", "50000.00");

        Order stopLoss = bracket.Orders[1];
        Order takeProfit = bracket.Orders[2];
        h.Accept(stopLoss);
        h.Accept(takeProfit);

        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(1));
        Order slice2 = h.Client.Received<SubmitOrder>().Select(s => s.Order).Single(o => o.ClientOrderId.Value.EndsWith("E2", StringComparison.Ordinal));
        h.Accept(slice2);
        h.Client.EmitFilled(slice2, "T2", "0.500", "50100.00");

        h.TradingRuntime.OrderCoordinator.Process(new OrderPendingUpdate(stopLoss.ModuleHostId, stopLoss.StrategyId, stopLoss.MarketKey,
            stopLoss.ClientOrderId, stopLoss.VenueOrderId, stopLoss.AccountId, Guid.NewGuid(), h.Clock.Timestamp, h.Clock.Timestamp));
        h.TradingRuntime.OrderCoordinator.Process(new OrderPendingUpdate(takeProfit.ModuleHostId, takeProfit.StrategyId, takeProfit.MarketKey,
            takeProfit.ClientOrderId, takeProfit.VenueOrderId, takeProfit.AccountId, Guid.NewGuid(), h.Clock.Timestamp, h.Clock.Timestamp));

        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(2));
        Order slice3 = h.Client.Received<SubmitOrder>().Select(s => s.Order).Single(o => o.ClientOrderId.Value.EndsWith("E3", StringComparison.Ordinal));
        h.Accept(slice3);
        h.Client.EmitFilled(slice3, "T3", "0.500", "50200.00");
        Assert.Equal(2, h.Client.Received<ModifyOrder>().Count());

        h.TradingRuntime.OrderCoordinator.Process(new OrderUpdated(stopLoss.ModuleHostId, stopLoss.StrategyId, stopLoss.MarketKey,
            stopLoss.ClientOrderId, stopLoss.VenueOrderId, stopLoss.AccountId, Quantity.Parse("1.000"), stopLoss.Price, stopLoss.TriggerPrice,
            Guid.NewGuid(), h.Clock.Timestamp, h.Clock.Timestamp));
        h.TradingRuntime.OrderCoordinator.Process(new OrderUpdated(takeProfit.ModuleHostId, takeProfit.StrategyId, takeProfit.MarketKey,
            takeProfit.ClientOrderId, takeProfit.VenueOrderId, takeProfit.AccountId, Quantity.Parse("1.000"), takeProfit.Price, takeProfit.TriggerPrice,
            Guid.NewGuid(), h.Clock.Timestamp, h.Clock.Timestamp));

        var afterUpdate = h.Client.Received<ModifyOrder>().Skip(2).ToList();
        Assert.Equal(2, afterUpdate.Count);
        Assert.All(afterUpdate, m => Assert.Equal(1.5m, m.Quantity!.Value.Value));
    }
}
