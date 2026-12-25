using Bytex.Core.Engines;
using Bytex.Core.Tests.Support;
using Xunit;

namespace Bytex.Core.Tests.Engines;

// A node whose every reconcile threw looked exactly like one reconciling cleanly with nothing to correct: checks
// nothing, differences nothing, status running. That is how a node which could not place an order for an hour -
// because every signed request was refused - showed as healthy on a page while the reason sat in a log nobody
// reads.
//
// An attempt that never produced a report is not a reconciliation that found nothing, and the two must not count
// as the same thing.
public sealed class ReconcileSaysWhenItFailedTests
{
    private static OrderCoordinator Engine() => new ExecHarness().Engine;

    [Fact]
    public void A_fresh_engine_has_failed_nothing()
    {
        OrderCoordinator engine = Engine();

        Assert.Equal(0, engine.ReconciliationFailures);
        Assert.Null(engine.LastReconciliationError);
        Assert.Null(engine.LastReconciliationFailure);
    }

    /// <summary><b>A failed attempt is counted and says why.</b></summary>
    [Fact]
    public void A_failed_attempt_is_counted_and_carries_its_reason()
    {
        OrderCoordinator engine = Engine();

        engine.RecordReconciliationFailure("Bybit error 10002: invalid request, please check your server timestamp");

        Assert.Equal(1, engine.ReconciliationFailures);
        Assert.Contains("10002", engine.LastReconciliationError!, StringComparison.Ordinal);
        Assert.NotNull(engine.LastReconciliationFailure);
    }

    /// <summary>They accumulate, because a node drifting away from its venue does it once a minute, not once.</summary>
    [Fact]
    public void Failures_accumulate()
    {
        OrderCoordinator engine = Engine();

        engine.RecordReconciliationFailure("first");
        engine.RecordReconciliationFailure("second");
        engine.RecordReconciliationFailure("third");

        Assert.Equal(3, engine.ReconciliationFailures);
        Assert.Equal("third", engine.LastReconciliationError);
    }

    /// <summary>
    /// A failure does not pretend a check happened. This is the distinction the whole thing exists for: without
    /// it, a page showing "checks 0, differences 0" cannot tell a node that reconciled cleanly from one that never
    /// managed to ask.
    /// </summary>
    [Fact]
    public void A_failure_is_not_counted_as_a_check()
    {
        OrderCoordinator engine = Engine();
        long checksBefore = engine.ReconciliationCount;

        engine.RecordReconciliationFailure("the venue refused");

        Assert.Equal(checksBefore, engine.ReconciliationCount);
        Assert.Equal(0, engine.ReconciledDifferences);
        Assert.Equal(1, engine.ReconciliationFailures);
    }

    /// <summary>An attempt that failed without a message still says something rather than nothing.</summary>
    [Fact]
    public void A_failure_without_a_message_still_says_something()
    {
        OrderCoordinator engine = Engine();

        engine.RecordReconciliationFailure("   ");

        Assert.False(string.IsNullOrWhiteSpace(engine.LastReconciliationError));
    }

    [Fact]
    public void Unadoptable_external_order_and_position_reports_record_reconciliation_failures()
    {
        ExecHarness h = new();
        Bytex.Core.Model.Identifiers.MarketKey unknown = Bytex.Core.Model.Identifiers.MarketKey.Parse("bx-market:v2/BINANCE/SOLUSDT");
        Bytex.Core.Model.Primitives.UnixNanos now = TestOrders.T0;

        Bytex.Core.Model.Reports.OrderStatusReport missingOrderInstrument = new(
            TestIds.BinanceAccount,
            unknown,
            null,
            new Bytex.Core.Model.Identifiers.VenueOrderId("V-UNKNOWN"),
            Bytex.Core.Model.OrderSide.Buy,
            Bytex.Core.Model.OrderType.Limit,
            Bytex.Core.Model.TimeInForce.Gtc,
            Bytex.Core.Model.OrderStatus.Accepted,
            Bytex.Core.Model.Primitives.Quantity.Parse("1.000"),
            Bytex.Core.Model.Primitives.Quantity.Parse("0.000"),
            now,
            now,
            now,
            Guid.NewGuid());
        Bytex.Core.Model.Reports.PositionStatusReport missingPosInstrument = new(
            TestIds.BinanceAccount,
            unknown,
            Bytex.Core.Model.PositionSide.Long,
            Bytex.Core.Model.Primitives.Quantity.Parse("1.000"),
            now,
            now,
            Guid.NewGuid(),
            AvgPxOpen: 100m);
        Bytex.Core.Model.Reports.PositionStatusReport missingPosPrice = new(
            TestIds.BinanceAccount,
            TestIds.BtcUsdt,
            Bytex.Core.Model.PositionSide.Long,
            Bytex.Core.Model.Primitives.Quantity.Parse("1.000"),
            now,
            now,
            Guid.NewGuid());

        h.Engine.ReconcileMassStatus(new Bytex.Core.Model.Reports.ExecutionMassStatus(
            h.Client.ClientId,
            TestIds.BinanceAccount,
            TestIds.Binance,
            [missingOrderInstrument],
            [],
            [missingPosInstrument, missingPosPrice],
            now,
            Guid.NewGuid()));

        Assert.Equal(3, h.Engine.ReconciliationFailures);
        Assert.Contains("without a price", h.Engine.LastReconciliationError!, StringComparison.Ordinal);
    }
}
