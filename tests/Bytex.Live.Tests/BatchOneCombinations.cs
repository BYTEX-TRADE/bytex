using Bytex.Core.Adapters;
using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Timing;
using Bytex.Core.Trading;
using Bytex.Core.TradingRuntime;
using Bytex.Live.Control;
using Bytex.Live.Persistence;
using Bytex.Live.Sandbox;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests;

public sealed class BatchOneCombinations
{
    private static readonly CurrencyPair Spot = TestInstruments.BtcUsdt();

    private sealed class Wallet(TradingRuntime runtime, string suffix) : ExecutionClientBase(
        new ClientId("paper-" + suffix), Spot.Id.Venue, new AccountId("BINANCE-" + suffix),
        AccountType.Cash, null, OmsType.Netting, runtime.Services)
    {
        public List<SubmitOrder> Attempts { get; } = [];
        public List<CancelOrder> Cancels { get; } = [];

        public void Balance(decimal value) => GenerateAccountState([
            AccountBalance.Unlocked(new Money(value, Currencies.USDT)),
            AccountBalance.Unlocked(new Money(4m, Currencies.BTC))], [], true, Clock.Timestamp);

        public override Task SubmitOrderAsync(SubmitOrder command, CancellationToken ct)
        {
            Attempts.Add(command);
            var order = command.Order;
            VenueOrderId venueId = new("venue-" + order.ClientOrderId.Value);
            GenerateOrderSubmitted(order.StrategyId, order.MarketKey, order.ClientOrderId, Clock.Timestamp);
            GenerateOrderAccepted(order.StrategyId, order.MarketKey, order.ClientOrderId, venueId, Clock.Timestamp);
            if (order.Type == OrderType.Market)
            {
                GenerateOrderFilled(order.StrategyId, order.MarketKey, order.ClientOrderId, venueId, command.PositionId,
                    new TradeId("trade-" + order.ClientOrderId.Value), order.Side, order.Type, order.Quantity,
                    Spot.MakePrice(order.IsReduceOnly ? 80m : 100m), Currencies.USDT, Money.Zero(Currencies.USDT),
                    LiquiditySide.Taker, Clock.Timestamp);
            }

            return Task.CompletedTask;
        }

        public override Task CancelOrderAsync(CancelOrder command, CancellationToken ct)
        {
            Cancels.Add(command);
            GenerateOrderCanceled(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, Clock.Timestamp);
            return Task.CompletedTask;
        }

        public override Task ModifyOrderAsync(ModifyOrder command, CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public async Task UnacknowledgedCloseSurfacesResidualExposure()
    {
        using CapturingLoggerFactory logs = new();
        await using TradingNode node = new(new TradingNodeConfig { ClosePositionsOnStop = true }, loggerFactory: logs);
        var runtime = node.TradingRuntime;
        runtime.Cache.AddInstrument(Spot);
        FakeExecutionClient venue = new(new ClientId("paper"), Spot.Id.Venue, runtime.Services, new Journal()) { MarketFillPrice = 100m };
        node.AddExecutionClient(venue);
        ProbeStrategy owner = new();
        node.AddStrategy(owner);
        await node.StartAsync();
        await node.Loop.InvokeAsync(() => owner.Submit(owner.Orders.Market(Spot.Id, OrderSide.Buy, Spot.MakeQuantity(1))));
        await node.Loop.InvokeAsync(() => { });
        Assert.Single(runtime.Cache.PositionsOpen());
        venue.AcceptNothing = true;
        await node.StopAsync();
        Assert.True(venue.Submitted.Last().Order.IsReduceOnly);
        Assert.Single(runtime.Cache.PositionsOpen());
        Assert.Contains("1 open positions", await logs.WaitForAsync("Shutdown deadline reached"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("halt", true)]
    [InlineData("halt", false)]
    [InlineData("stop", true)]
    [InlineData("stop", false)]
    [InlineData("loss", true)]
    [InlineData("loss", false)]
    public async Task AccountClosureUnderQuota(string action, bool reversed)
    {
        var policy = new OrderPolicyConfig
        {
            MaxOrderSubmitRate = 4,
            OrderRateInterval = TimeSpan.FromMinutes(10),
            LossWatchInterval = TimeSpan.FromMinutes(10),
        };
        await using TradingNode node = new(new TradingNodeConfig
        {
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox, OrderPolicy = policy },
            CancelOrdersOnStop = action == "stop",
            ClosePositionsOnStop = action == "stop",
            ReconcileOnStart = false,
        });
        var runtime = node.TradingRuntime;
        runtime.Cache.AddInstrument(Spot);
        Wallet small = new(runtime, "A");
        Wallet large = new(runtime, "B");
        Wallet[] clients = reversed ? [large, small] : [small, large];
        foreach (var client in clients)
        {
            node.AddExecutionClient(client);
        }

        ProbeStrategy owner = new();
        node.AddStrategy(owner);
        await node.StartAsync();
        foreach (var client in clients.Reverse())
        {
            client.Balance(client == small ? 500m : 10_000m);
        }

        void Send(Wallet wallet, Order order)
        {
            runtime.Cache.AddOrder(order);
            runtime.OrderPolicy.Execute(new SubmitOrder(order.ModuleHostId, order.StrategyId, order, null, null,
                wallet.ClientId, Guid.NewGuid(), runtime.Clock.Timestamp));
        }

        await node.Loop.InvokeAsync(() =>
        {
            runtime.MarketDataService.OnData(TestInstruments.Quote(Spot, 100, 100, runtime.Clock.Timestamp));
            var tooLarge = owner.Orders.Limit(Spot.Id, OrderSide.Buy, Spot.MakeQuantity(9), Spot.MakePrice(99));
            Send(small, tooLarge);
            Assert.Equal(OrderStatus.Denied, tooLarge.Status);
            foreach (var wallet in clients)
            {
                Send(wallet, owner.Orders.Market(Spot.Id, OrderSide.Buy, Spot.MakeQuantity(wallet == small ? 1m : 2m)));
                Send(wallet, owner.Orders.Limit(Spot.Id, OrderSide.Buy, Spot.MakeQuantity(0.1m), Spot.MakePrice(60)));
            }

            var overQuota = owner.Orders.Limit(Spot.Id, OrderSide.Buy, Spot.MakeQuantity(1), Spot.MakePrice(60));
            Send(large, overQuota);
            Assert.Equal(OrderStatus.Denied, overQuota.Status);
            Assert.Contains("rate", Assert.Single(overQuota.Events.OfType<OrderDenied>()).Reason, StringComparison.OrdinalIgnoreCase);
        });

        await node.Loop.InvokeAsync(() => { });
        var lots = runtime.Cache.PositionsOpen().ToDictionary(p => p.AccountId, p => p.Id);
        Assert.Equal(2, lots.Count);
        if (action == "loss")
        {
            await node.Loop.InvokeAsync(() =>
            {
                runtime.OrderPolicy.SetLimits(new RiskLimits
                {
                    MaxLossPerPeriod = RiskLimit.Of(new Money(10m, Currencies.USDT)),
                    OnLossLimit = LossLimitBreach.Flatten,
                });
                runtime.MarketDataService.OnData(TestInstruments.Quote(Spot, 80, 80, runtime.Clock.Timestamp));
                runtime.OrderPolicy.WatchOpenLoss();
            });
        }
        else if (action == "halt")
        {
            node.Halt(cancelOrders: true, closePositions: true);
        }
        else
        {
            await node.StopAsync();
        }

        if (node.IsRunning)
        {
            await node.Loop.InvokeAsync(() => { });
            await node.Loop.InvokeAsync(() => { });
        }

        foreach (var wallet in clients)
        {
            var close = Assert.Single(wallet.Attempts, c => c.Order.IsReduceOnly);
            Assert.Equal(lots[wallet.AccountId], close.PositionId);
            Assert.Equal(wallet == small ? 1m : 2m, close.Order.Quantity.Value);
            Assert.Equal(wallet.Attempts[1].Order.ClientOrderId, Assert.Single(wallet.Cancels).ClientOrderId);
            Assert.Equal(OrderStatus.Filled, close.Order.Status);
        }

        Assert.Empty(runtime.Cache.OrdersOpen());
        Assert.Empty(runtime.Cache.PositionsOpen());
    }
}
