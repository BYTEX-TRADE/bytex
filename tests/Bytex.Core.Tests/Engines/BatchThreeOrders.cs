using System.Text.Json;
using Bytex.Core.Engines;
using Bytex.Core.Messaging;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Core.Tests.Engines;

public sealed class BatchThreeOrders
{
    private static readonly UnixNanos Now = TestOrders.T0;
    private static readonly MarketKey Market = TestIds.BtcUsdt;
    private static readonly OrderStatusReport OutsideOrder = new(TestIds.BinanceAccount, Market,
        null, new VenueOrderId("venue-manual"), OrderSide.Buy, OrderType.Limit, TimeInForce.Gtc,
        OrderStatus.Accepted, Quantity.Parse("1.0"), Quantity.Parse("0"), Now, Now, Now, Guid.NewGuid(), Price.Parse("70.00"));

    [Fact]
    public void Issue3551_FinerPartialFillConservesReportedQuantity()
    {
        var report = OutsideOrder with { FilledQuantity = Quantity.Parse("0.125") };
        Assert.Equal(0.875m, report.LeavesQuantity.Value);
        Assert.Equal(report.Quantity.Value, report.LeavesQuantity.Value + report.FilledQuantity.Value);
    }

    [Fact]
    public void Issue4832_BadRiskLimitLiteralsReturnJsonDiagnostics()
    {
        foreach (var literal in new[] { "\"3x%\"", "\"9999999999999999999999999999999999999%\"", "{}", "[]", "false", "8" })
        {
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RiskLimit>(literal));
        }

        Assert.Equal(8.5m, JsonSerializer.Deserialize<RiskLimit>("\"8.5%\"")!.Percent);
    }

    [Fact]
    public void Issue4623_DefaultRoutesAreRetiredAtDisposal() => CheckShutdown(new ExecHarness());

    private static void CheckShutdown(ExecHarness h)
    {
        var data = new MarketDataService(h.Bus, h.Cache);
        var source = new RecordingDataClient(h.Services, TestIds.Binance);
        data.RegisterDefaultClient(source);
        h.Engine.RegisterDefaultClient(h.Client);
        Assert.Same(source, data.ClientFor(null, TestIds.Bybit));
        Assert.Same(h.Client, h.Engine.ClientFor(null, TestIds.Bybit));
        data.Dispose();
        h.Engine.Dispose();
        Assert.Null(data.ClientFor(null, TestIds.Bybit));
        Assert.Null(h.Engine.ClientFor(null, TestIds.Bybit));
        Assert.Null(data.ClientFor(null, Market.Venue));
        Assert.Null(h.Engine.ClientFor(null, Market.Venue));
    }

    [Fact]
    public void Issue5269_BadFillsCannotLeaveAnAdoptedOrder() => CheckAdoption(new ExecHarness());

    private static void CheckAdoption(ExecHarness h)
    {
        var report = OutsideOrder with { FilledQuantity = Quantity.Parse("0.250"), OrderStatus = OrderStatus.PartiallyFilled };
        FillReport trade = new(report.AccountId, Market, report.VenueOrderId, new TradeId("trade-1"),
            OrderSide.Buy, report.FilledQuantity, report.Price!.Value, Money.Parse("0.02 USDT"), LiquiditySide.Maker, Now, Now, Guid.NewGuid());
        var before = h.Engine.ReconciledDifferences;
        var empty = trade with { LastQty = Quantity.Parse("0") };
        foreach (IReadOnlyList<FillReport>? invalid in new IReadOnlyList<FillReport>?[]
            { null, [trade, null!], [empty], [trade, empty with { TradeId = new TradeId("trade-2") }] })
        {
            var failure = Record.Exception(() => h.Engine.ReconcileOrderReport(report, invalid!));
            Assert.Null(h.Cache.OrderForVenueId(report.VenueOrderId));
            Assert.Equal(before, h.Engine.ReconciledDifferences);
            Assert.IsAssignableFrom<ArgumentException>(failure);
        }

        h.Engine.ReconcileOrderReport(report, [trade]);
        var adopted = h.Cache.OrderForVenueId(report.VenueOrderId)!;
        Assert.Equal(report.FilledQuantity, adopted.FilledQuantity);
        h.Engine.ReconcileOrderReport(report, [trade]);
        Assert.Same(adopted, h.Cache.OrderForVenueId(report.VenueOrderId));
        var filled = Assert.Single(adopted.Events.OfType<OrderFilled>());
        Assert.Equal(trade.TradeId, filled.TradeId);
        Assert.Equal(trade.Commission, filled.Commission);
    }

    [Fact]
    public void BatchThreeVenueRejectionWorkflow_MissingCommandAndForeignVenueReply()
    {
        var h = new ExecHarness();
        var working = h.SubmitAndAccept(TestOrders.Limit("working", Market, OrderSide.Buy, "1.000", "70.00"));
        h.Engine.Process(TestEvents.PendingUpdate(working));
        int pendingEvents = working.Events.Count;
        var missing = new ModifyOrder(working.ModuleHostId, working.StrategyId, Market,
            new ClientOrderId("uncached"), working.VenueOrderId, null, Price.Parse("71.00"), null, null, Guid.NewGuid(), Now);

        h.Engine.Execute(missing);
        var local = Assert.Single(h.OrderEvents.Of<OrderModifyRejected>());
        Assert.Equal(missing.ClientOrderId, local.ClientOrderId);
        Assert.Equal(missing.VenueOrderId, local.VenueOrderId);
        Assert.Empty(h.Client.Received<ModifyOrder>());
        Assert.Equal(pendingEvents, working.Events.Count);
        Assert.Equal(OrderStatus.PendingUpdate, working.Status);
        Assert.True(h.Cache.IsOrderInflight(working.ClientOrderId));

        var venue = new OrderModifyRejected(working.ModuleHostId, working.StrategyId, Market,
            new ClientOrderId("venue-echo"), working.VenueOrderId, working.AccountId,
            "price refused", Guid.NewGuid(), Now, Now);
        h.Engine.OnOrderEvent(venue with { StrategyId = TestIds.OtherStrategy, EventId = Guid.NewGuid() });
        Assert.Equal(pendingEvents, working.Events.Count);
        Assert.Equal(OrderStatus.PendingUpdate, working.Status);

        h.Engine.OnOrderEvent(venue);
        Assert.Equal(OrderStatus.Accepted, working.Status);
        Assert.False(h.Cache.IsOrderInflight(working.ClientOrderId));
        var applied = Assert.Single(working.Events.OfType<OrderModifyRejected>());
        Assert.Equal(venue.EventId, applied.EventId);
        Assert.Equal(working.ClientOrderId, applied.ClientOrderId);
        Assert.Equal(applied, Assert.Single(h.OrderEvents.Of<OrderModifyRejected>(), e => e.EventId == venue.EventId));
    }

    private static OrderPolicy CreatePolicy(ExecHarness h)
    {
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount,
            (Currencies.USDT, 1_000m, 0m), (Currencies.BTC, 1m, 0m))));
        var policy = new OrderPolicy(h.Bus, h.Cache, h.Portfolio, new OrderPolicyConfig
        {
            Limits = new RiskLimits { MaxDrawdown = RiskLimit.Of(Money.Parse("20 USDT")) },
        });
        policy.Initialize(h.Clock, NullLoggerFactory.Instance);
        return policy;
    }

    [Fact]
    public void Issue5265_DrawdownOnlyAdvancesLossAndTotalDenials()
    {
        var h = new ExecHarness();
        CheckDrawdown(h, CreatePolicy(h));
    }

    private static void CheckDrawdown(ExecHarness h, OrderPolicy policy)
    {
        void Submit(string id)
        {
            var order = TestOrders.Limit(id, Market, OrderSide.Buy, "0.010", "95.00");
            h.Cache.AddOrder(order);
            h.Bus.Send(Endpoints.OrderPolicyExecute, new SubmitOrder(order.ModuleHostId, order.StrategyId, order,
                null, null, null, Guid.NewGuid(), Now));
        }

        Submit("first");
        Assert.Single(h.Client.Received<SubmitOrder>());
        var id = new PositionId("round-trip");
        var entry = TestOrders.Market("buy", Market, OrderSide.Buy, "1.000");
        var exit = TestOrders.Market("sell", Market, OrderSide.Sell, "1.000");
        var position = new Position(TestInstruments.BtcUsdt(), TestEvents.Filled(entry, "t1", "1.000", "100.00", positionId: id));
        position.Apply(TestEvents.Filled(exit, "t2", "1.000", "75.00", positionId: id));
        h.Cache.AddPosition(position);
        long total = policy.DeniedCount;
        List<OrderDenied> denied = [];
        h.Bus.Subscribe(Topics.AllOrderEvents, e => { if (e is OrderDenied denial) { denied.Add(denial); } });
        Submit("second");
        Assert.StartsWith("DRAWDOWN_LIMIT", Assert.Single(denied).Reason, StringComparison.Ordinal);
        Assert.Single(h.Client.Received<SubmitOrder>());
        Assert.Equal(total + 1, policy.DeniedCount);
        Assert.Equal(1, policy.LossLimitDeniedCount);
        Assert.Equal(0, policy.CapDeniedCount + policy.MarginDeniedCount + policy.ExposureLimitDeniedCount);
    }

    [Fact]
    public void BatchThreeOrderWorkflow_MissingAmendmentDrawdownAdoptionAndShutdown()
    {
        var h = new ExecHarness();
        var policy = CreatePolicy(h);
        List<OrderModifyRejected> rejected = [];
        h.Bus.Subscribe(Topics.OrderEvents(TestIds.Strategy), e => { if (e is OrderModifyRejected r) { rejected.Add(r); } });
        var request = new ModifyOrder(TestIds.ModuleHost, TestIds.Strategy, Market, new ClientOrderId("never-submitted"),
            new VenueOrderId("missing"), null, Price.Parse("87.00"), null, null, Guid.NewGuid(), Now);
        h.Bus.Send(Endpoints.OrderPolicyExecute, request);
        Assert.Equal(request.ClientOrderId, Assert.Single(rejected).ClientOrderId);
        Assert.Equal(request.VenueOrderId, rejected[0].VenueOrderId);
        h.Engine.Execute(request with { CommandId = Guid.NewGuid() });
        Assert.Equal(2, rejected.Count);
        Assert.Empty(h.Client.Commands);
        CheckDrawdown(h, policy);
        CheckAdoption(h);
        CheckShutdown(h);
    }
}
