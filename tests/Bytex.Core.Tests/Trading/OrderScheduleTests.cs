using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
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

    [Theory]
    [InlineData(1500, 4)]
    [InlineData(2500, 3)]
    [InlineData(4500, 2)]
    public void Restarting_the_runtime_resumes_only_future_twap_slots_on_the_original_clock(int restartMs, int expected)
    {
        using TradingRuntimeHarness h = new();
        TwapSchedule schedule = new(new TwapScheduleConfig { Horizon = TimeSpan.FromSeconds(4), Interval = TimeSpan.FromSeconds(1) });
        h.TradingRuntime.ModuleHost.AddOrderSchedule(schedule);
        var strategy = h.StartWithStrategy();
        var parent = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("0.011"),
            orderScheduleId: schedule.OrderScheduleId);
        strategy.DoSubmit(parent);
        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(1));
        Assert.Equal(2, h.Client.Received<SubmitOrder>().Count());

        h.TradingRuntime.Stop();
        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromMilliseconds(restartMs));
        h.TradingRuntime.Start();
        Assert.Equal(2, h.Client.Received<SubmitOrder>().Count());
        foreach (int second in new[] { 2, 3, 5 })
        {
            if (second * 1000 > restartMs)
            {
                h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(second));
            }
        }

        var children = h.Client.Received<SubmitOrder>().Select(c => c.Order).ToArray();
        Assert.Equal(expected, children.Length);
        Assert.Equal(expected, children.Select(o => o.ClientOrderId).Distinct().Count());
        Assert.Empty(schedule.Working);
        if (expected > 2)
        {
            Assert.Equal(TestOrders.T0 + TimeSpan.FromSeconds(3), children[^1].CreatedTime);
            Assert.Equal(0.002m, children[^1].Quantity.Value);
        }
    }

    [Fact]
    public void Skipping_the_last_uneven_lot_finishes_the_schedule_on_restart()
    {
        using TradingRuntimeHarness h = new();
        h.Cache.AddInstrument(TestInstruments.BtcUsdt(sizeIncrement: 15m));
        TwapSchedule schedule = new(new TwapScheduleConfig { Horizon = TimeSpan.FromSeconds(3), Interval = TimeSpan.FromSeconds(1) });
        h.TradingRuntime.ModuleHost.AddOrderSchedule(schedule);
        var strategy = h.StartWithStrategy();
        var parent = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("525.000"),
            orderScheduleId: schedule.OrderScheduleId);
        strategy.DoSubmit(parent);
        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(1));
        // 35 lots in three slots. The last 11 lots are missed, never sent on restart.
        Assert.Equal([180m, 180m], h.Client.Received<SubmitOrder>().Select(c => c.Order.Quantity.Value));
        h.TradingRuntime.Stop();
        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(2));
        h.TradingRuntime.Start();

        Assert.Empty(schedule.Working);
        Assert.DoesNotContain(h.Clock.TimerNames, name => name.Contains("twap-", StringComparison.Ordinal));
        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(10));
        Assert.Equal(2, h.Client.Received<SubmitOrder>().Count());
    }

    [Theory]
    [InlineData(1500, 3)]
    [InlineData(2500, 2)]
    public void The_last_inverse_quote_slot_takes_its_entire_remainder_with_it(int restartMs, int expected)
    {
        using TradingRuntimeHarness h = new();
        CryptoPerpetual inverse = new(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("BTCUSD-PERP"), TestIds.Binance),
            AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
            BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USD, SettlementCurrency = Currencies.BTC,
            IsInverse = true, Multiplier = new Quantity(100m, 0),
            PricePrecision = 2, PriceIncrement = new Price(.01m, 2),
            SizePrecision = 0, SizeIncrement = new Quantity(1m, 0),
        });
        h.Cache.AddInstrument(inverse);
        TwapSchedule schedule = new(new TwapScheduleConfig { Horizon = TimeSpan.FromSeconds(3), Interval = TimeSpan.FromSeconds(1) });
        h.TradingRuntime.ModuleHost.AddOrderSchedule(schedule);
        var strategy = h.StartWithStrategy();
        var parent = strategy.Factory.Limit(inverse.Id, OrderSide.Buy, Quantity.Parse("525.00"), Price.Parse("50000.00"),
            quoteQuantity: true, orderScheduleId: schedule.OrderScheduleId);
        strategy.DoSubmit(parent);
        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(1));
        var sent = h.Client.Received<SubmitOrder>().Select(c => c.Order.Quantity.Value).ToArray();
        Assert.Equal(2, sent.Length);

        h.TradingRuntime.Stop();
        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromMilliseconds(restartMs));
        h.TradingRuntime.Start();
        Assert.Equal(expected == 3, schedule.Working.Contains(parent.ClientOrderId));
        Assert.Equal(expected == 3, h.Clock.TimerNames.Any(name => name.Contains("twap-", StringComparison.Ordinal)));
        if (restartMs < 2000)
        {
            h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(2));
        }

        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(10));

        // With a 100 USD face, the last slot can own 125, including a sub-contract remainder of 25.
        var children = h.Client.Received<SubmitOrder>().Select(c => c.Order).ToArray();
        Assert.Equal(expected, children.Length);
        if (expected == 3)
        {
            Assert.Equal(525m - sent.Sum(), children[^1].Quantity.Value);
            Assert.Equal(TestOrders.T0 + TimeSpan.FromSeconds(2), children[^1].CreatedTime);
        }
        else
        {
            Assert.Equal(sent, children.Select(c => c.Quantity.Value));
        }

        Assert.Empty(schedule.Working);
        Assert.DoesNotContain(h.Clock.TimerNames, name => name.Contains("twap-", StringComparison.Ordinal));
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
}
