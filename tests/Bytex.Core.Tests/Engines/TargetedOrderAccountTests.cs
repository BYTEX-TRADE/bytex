using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Trading;

namespace Bytex.Core.Tests.Engines;

/// <summary>
/// Two execution clients on one venue: an order that names a position and no client is sent to the client of the
/// position's account, so it is that account's money that has to cover it.
/// </summary>
public sealed class TargetedOrderAccountTests
{
    private static readonly AccountId SecondAccount = new("BINANCE-002");

    [Fact]
    public void A_sale_of_a_position_on_the_second_account_is_checked_against_what_that_account_holds()
    {
        using TradingRuntimeHarness h = new();
        (RecordingExecutionClient second, ProbeStrategy strategy) = Start(h, AccountType.Cash);
        Position position = Open(h, second, strategy);
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 100_000m, 0m))));
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(SecondAccount, (Currencies.BTC, 1m, 0m), (Currencies.USDT, 0m, 0m))));

        LimitOrder sale = strategy.Factory.Limit(TestIds.BtcUsdt, OrderSide.Sell, Quantity.Parse("1.000"), Price.Parse("1000.00"));
        strategy.DoSubmit(sale, position.Id);

        Assert.Contains(second.Received<SubmitOrder>(), command => command.Order == sale);
    }

    [Fact]
    public void An_addition_to_a_position_on_the_second_account_needs_margin_there()
    {
        using TradingRuntimeHarness h = new();
        (RecordingExecutionClient second, ProbeStrategy strategy) = Start(h, AccountType.Margin);
        h.Cache.AddAccount(new MarginAccount(TestEvents.MarginState(TestIds.BinanceAccount, (Currencies.USDT, 100_000m, 0m))));
        h.Cache.AddAccount(new MarginAccount(TestEvents.MarginState(SecondAccount, (Currencies.USDT, 100_000m, 0m))));
        Position position = Open(h, second, strategy);
        h.Cache.AddAccount(new MarginAccount(TestEvents.MarginState(SecondAccount, (Currencies.USDT, 10m, 0m))));

        LimitOrder addition = strategy.Factory.Limit(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"), Price.Parse("1000.00"));
        strategy.DoSubmit(addition, position.Id);

        Assert.Equal(OrderStatus.Denied, addition.Status);
        Assert.StartsWith("INSUFFICIENT_MARGIN", Assert.IsType<OrderDenied>(addition.LastEvent).Reason);
        Assert.DoesNotContain(second.Received<SubmitOrder>(), command => command.Order == addition);
    }

    private static (RecordingExecutionClient, ProbeStrategy) Start(TradingRuntimeHarness h, AccountType secondType)
    {
        RecordingExecutionClient second = new(h.TradingRuntime.Services, TestIds.Binance, clientId: "SECOND",
            accountType: secondType, accountId: SecondAccount);
        h.TradingRuntime.OrderCoordinator.RegisterClient(second);
        h.Cache.AddQuoteTick(new QuoteTick(TestIds.BtcUsdt, Price.Parse("1000.00"), Price.Parse("1000.00"),
            Quantity.Parse("1.000"), Quantity.Parse("1.000"), TestOrders.T0, TestOrders.T0));
        return (second, h.StartWithStrategy());
    }

    private static Position Open(TradingRuntimeHarness h, RecordingExecutionClient client, ProbeStrategy strategy)
    {
        MarketOrder entry = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"));
        strategy.DoSubmit(entry, clientId: client.ClientId);
        client.EmitSubmitted(entry);
        client.EmitAccepted(entry, "V-entry");
        client.EmitFilled(entry, "entry", "1.000", "1000.00");
        return Assert.Single(h.Cache.PositionsOpen());
    }
}
