using Bytex.Backtest;
using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Examples.Oracle;

namespace Bytex.Backtest.Tests;

public sealed class OracleOrderRecoveryTests
{
    [Theory]
    [InlineData("oracle-stop", "rejected")]
    [InlineData("oracle-target", "rejected")]
    [InlineData("oracle-stop", "denied")]
    [InlineData("oracle-stop", "expired")]
    [InlineData("oracle-stop", "cancel-rejected")]
    [InlineData("oracle-stop", "modify-rejected")]
    public void Protective_order_failure_latches_entries_and_submits_one_reduce_only_recovery(
        string failedLegTag,
        string failureKind)
    {
        using SimHarness harness = SimHarness.Spot(new SimOptions
        {
            LatencyModel = new LatencyModel(TimeSpan.FromSeconds(5), TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero),
        });
        OracleStrategy strategy = StartWithOpenLong(harness);
        Order failedLeg = Assert.Single(
            harness.Engine.Cache.OrdersOpen(marketKey: harness.Id, strategyId: strategy.StrategyId),
            order => order.Tags.Contains(failedLegTag, StringComparer.Ordinal));
        OrderEvent failure = FailureEvent(failedLeg, failureKind);

        if (failureKind != "denied")
        {
            failedLeg.Apply(failure);
        }

        strategy.HandleOrderEvent(failure);

        Order recovery = Assert.Single(RecoveryOrders(harness, strategy));
        Assert.True(recovery.IsReduceOnly);
        Assert.Equal(OrderSide.Sell, recovery.Side);
        Assert.True(recovery.Quantity <= Assert.Single(harness.Engine.Cache.PositionsOpen(
            marketKey: harness.Id, strategyId: strategy.StrategyId)).Quantity);
        Assert.Equal(OrderStatus.Initialized, recovery.Status);

        strategy.HandleOrderEvent(failure);
        Assert.Single(RecoveryOrders(harness, strategy));
        Assert.DoesNotContain(harness.Engine.Cache.OrdersOpen(
            marketKey: harness.Id, strategyId: strategy.StrategyId),
            order => order.Tags.Contains("oracle-entry", StringComparer.Ordinal));

        int decisionsBeforeNextBar = strategy.Decisions.Count;
        harness.Bar(61 * 60_000L, 11_200m, 11_230m, 11_180m, 11_210m);
        harness.Engine.Run(streaming: true);

        Assert.DoesNotContain(strategy.Decisions.Skip(decisionsBeforeNextBar),
            decision => decision.Action == OracleAction.EnterLong);
        Assert.Contains(strategy.Decisions.Skip(decisionsBeforeNextBar),
            decision => decision.RejectionReasons.Contains(OracleRejectionReason.ProtectionFailure));
        Assert.Single(RecoveryOrders(harness, strategy));
    }

    [Fact]
    public void Shutdown_submits_a_reduce_only_close_for_oracle_owned_position()
    {
        using SimHarness harness = SimHarness.Spot();
        OracleStrategy strategy = StartWithOpenLong(harness);

        harness.Engine.End();

        Order shutdown = Assert.Single(
            harness.Engine.Cache.Orders(marketKey: harness.Id, strategyId: strategy.StrategyId),
            order => order.Tags.Contains("oracle-shutdown", StringComparer.Ordinal));
        Assert.True(shutdown.IsReduceOnly);
        Assert.Equal(OrderSide.Sell, shutdown.Side);
        Assert.Empty(harness.Engine.Cache.PositionsOpen(
            marketKey: harness.Id, strategyId: strategy.StrategyId));
    }

    private static OracleStrategy StartWithOpenLong(SimHarness harness)
    {
        OracleStrategy strategy = new(new OracleConfig
        {
            StrategyId = new StrategyId("Oracle-Protection-Recovery-Test"),
            MarketKey = harness.Id,
            CandleSeries = new CandleSeries(
                harness.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last)),
            Risk = new OracleRiskParameters
            {
                StopLossAtrMultiple = 150m,
                TakeProfitAtrMultiple = 300m,
            },
        });
        harness.Engine.AddStrategy(strategy);

        decimal price = 10_000m;
        for (int i = 1; i <= 60; i++)
        {
            decimal close = price + 20m;
            harness.Bar(i * 60_000L, price, close + 15m, price - 15m, close);
            price = close;
        }

        harness.Engine.Run(streaming: true);
        Assert.Single(harness.Engine.Cache.PositionsOpen(
            marketKey: harness.Id, strategyId: strategy.StrategyId));
        IReadOnlyList<Order> openOrders = harness.Engine.Cache.OrdersOpen(
            marketKey: harness.Id, strategyId: strategy.StrategyId);
        Assert.Single(openOrders, order => order.Tags.Contains("oracle-stop", StringComparer.Ordinal));
        Assert.Single(openOrders, order => order.Tags.Contains("oracle-target", StringComparer.Ordinal));
        return strategy;
    }

    private static IReadOnlyList<Order> RecoveryOrders(SimHarness harness, OracleStrategy strategy) =>
        harness.Engine.Cache.Orders(marketKey: harness.Id, strategyId: strategy.StrategyId)
            .Where(order => order.Tags.Contains("oracle-protection-failure", StringComparer.Ordinal))
            .ToList();

    private static OrderEvent FailureEvent(Order order, string failureKind)
    {
        UnixNanos timestamp = order.TsLast;
        Guid eventId = Guid.NewGuid();
        return failureKind switch
        {
            "rejected" => new OrderRejected(
                order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                order.AccountId, "scripted protective rejection", eventId, timestamp, timestamp),
            "denied" => new OrderDenied(
                order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                "scripted protective denial", eventId, timestamp, timestamp),
            "expired" => new OrderExpired(
                order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                order.VenueOrderId, order.AccountId, eventId, timestamp, timestamp),
            "cancel-rejected" => new OrderCancelRejected(
                order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                order.VenueOrderId, order.AccountId, "scripted cancel rejection", eventId, timestamp, timestamp),
            "modify-rejected" => new OrderModifyRejected(
                order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                order.VenueOrderId, order.AccountId, "scripted modify rejection", eventId, timestamp, timestamp),
            _ => throw new ArgumentOutOfRangeException(nameof(failureKind)),
        };
    }
}
