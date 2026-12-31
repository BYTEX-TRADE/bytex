using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

public sealed class ShutdownCloseTests
{
    [Theory]
    [InlineData(OrderSide.Sell, "1.000", true, true)]
    [InlineData(OrderSide.Sell, "1.001", true, false)]
    [InlineData(OrderSide.Sell, "1.000", false, false)]
    [InlineData(OrderSide.Buy, "1.000", true, false)]
    public void ShutdownSendsAReduceOnlyCloseThatFitsTheNettedPositionWithoutNamingIt(OrderSide side, string quantity, bool reduceOnly, bool sent)
    {
        using TradingRuntimeHarness h = new();
        var strategy = h.StartWithStrategy();
        var entry = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"));
        strategy.DoSubmit(entry);
        h.Client.EmitSubmitted(entry);
        h.Client.EmitFilled(entry, "entry", "1.000", "100.00");
        h.TradingRuntime.OrderCoordinator.BeginShutdown();

        var close = strategy.Factory.Market(TestIds.BtcUsdt, side, Quantity.Parse(quantity), reduceOnly: reduceOnly);
        strategy.DoSubmit(close);

        Assert.Equal(sent, h.Client.Received<SubmitOrder>().Any(command => command.Order == close));
        Assert.Equal(sent ? OrderStatus.Initialized : OrderStatus.Denied, close.Status);
    }

    [Fact]
    public void ShutdownDoesNotGuessWhichHedgedLegAnUnnamedCloseIsFor()
    {
        using TradingRuntimeHarness h = new(clientOms: OmsType.Hedging);
        var strategy = h.StartWithStrategy();
        var entry = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"));
        strategy.DoSubmit(entry);
        h.Client.EmitSubmitted(entry);
        h.Client.EmitFilled(entry, "entry", "1.000", "100.00");
        h.TradingRuntime.OrderCoordinator.BeginShutdown();

        var close = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Sell, Quantity.Parse("1.000"), reduceOnly: true);
        strategy.DoSubmit(close);

        Assert.Equal(OrderStatus.Denied, close.Status);
    }

    [Fact]
    public void ShutdownDoesNotSendAnUnnamedCloseToAnotherAccountThanThePositions()
    {
        using TradingRuntimeHarness h = new();
        RecordingExecutionClient other = new(h.TradingRuntime.Services, new Venue("MULTI"));
        h.TradingRuntime.OrderCoordinator.RegisterDefaultClient(other);
        var strategy = h.StartWithStrategy();
        var entry = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"));
        strategy.DoSubmit(entry, clientId: other.ClientId);
        other.EmitSubmitted(entry);
        other.EmitFilled(entry, "entry", "1.000", "100.00");
        h.TradingRuntime.OrderCoordinator.BeginShutdown();

        var close = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Sell, Quantity.Parse("1.000"), reduceOnly: true);
        strategy.DoSubmit(close);

        Assert.Equal(OrderStatus.Denied, close.Status);
        Assert.Empty(h.Client.Received<SubmitOrder>());
    }
}
