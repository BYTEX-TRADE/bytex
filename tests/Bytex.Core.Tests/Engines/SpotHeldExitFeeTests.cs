using System.Globalization;
using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Core.Tests.Engines;

public sealed class SpotHeldExitFeeTests
{
    [Theory]
    [InlineData(true, TradingState.Active, "0", "0.999")]
    [InlineData(true, TradingState.Reducing, "0", "0.999")]
    // The balance that includes the fill has not arrived; the wallet still shows only older coins.
    [InlineData(true, TradingState.Active, "0.005", "0.999")]
    [InlineData(false, TradingState.Active, "0", "1.000")]
    public void SpotBracketExitsSellTheCoinsTheFilledEntryDelivered(bool feeInBase, TradingState state, string wallet, string expected)
    {
        ExecHarness h = new();
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 1_000m, 0m),
            (Currencies.BTC, decimal.Parse(wallet, CultureInfo.InvariantCulture), 0m))));
        OrderPolicy policy = new(h.Bus, h.Cache, h.Portfolio);
        policy.Initialize(h.Clock, NullLoggerFactory.Instance);
        OrderList bracket = new OrderFactory(TestIds.ModuleHost, TestIds.Strategy, h.Clock).BracketOrder(TestIds.BtcUsdt, OrderSide.Buy,
            Quantity.Parse("1.000"), Price.Parse("90.00"), Price.Parse("110.00"), entryPrice: Price.Parse("100.00"), entryType: OrderType.Limit);
        h.Bus.Send(Endpoints.OrderPolicyExecute, new SubmitOrderList(TestIds.ModuleHost, TestIds.Strategy, bracket, null, null,
            h.Client.ClientId, Guid.NewGuid(), h.Clock.Timestamp));
        h.Client.EmitSubmitted(bracket.First);
        policy.SetTradingState(state);

        var fill = TestEvents.Filled(bracket.First, "entry", "1.000", "100.00");
        h.Engine.Process(feeInBase ? fill with { Commission = new Money(0.001m, Currencies.BTC) } : fill);

        // 1.000 bought less the 0.001 BTC fee leaves 0.999 BTC to sell.
        Order[] exits = h.Client.Received<SubmitOrder>().Select(command => command.Order).Where(order => order.IsSell).ToArray();
        Assert.Equal(2, exits.Length);
        Assert.All(exits, exit => Assert.Equal(Quantity.Parse(expected), exit.Quantity));
    }
}
