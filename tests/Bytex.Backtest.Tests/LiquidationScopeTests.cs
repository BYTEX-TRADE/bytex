using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

// A maintenance breach applies to one settlement currency across the account.
public sealed class LiquidationScopeTests
{
    [Theory]
    [InlineData(47400, true)]
    [InlineData(49000, false)]
    public void Working_orders_follow_their_collateral_even_on_a_flat_market(int mark, bool liquidated)
    {
        Instrument linear = TestInstruments.Perp();
        Instrument other = TestInstruments.EthSpot(TestInstruments.Sim);
        Instrument inverse = TestInstruments.InversePerp();
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "shared-collateral" });
        engine.AddInstrument(linear);
        engine.AddInstrument(other);
        engine.AddInstrument(inverse);
        SimulatedExchange venue = engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestInstruments.Sim,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(2600m, Currencies.USDT), new Money(1m, Currencies.BTC)],
            DefaultLeverage = 20m,
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        });

        ScriptedStrategy strategy = new(new ScriptedStrategyConfig
        {
            StrategyId = new StrategyId("Scope-001"),
            QuoteSubscriptions = [linear.Id, other.Id, inverse.Id],
        });
        engine.AddStrategy(strategy);
        LimitOrder? shared = null;
        LimitOrder? separate = null;
        strategy.At(Scripted.Ms(1500), s =>
        {
            s.Submit(s.Orders.Market(linear.Id, OrderSide.Buy, linear.MakeQuantity(1m)));
            shared = s.Submit(s.Orders.Limit(other.Id, OrderSide.Buy, other.MakeQuantity(0.010m), other.MakePrice(1500m)));
            separate = s.Submit(s.Orders.Limit(inverse.Id, OrderSide.Buy, inverse.MakeQuantity(10m), inverse.MakePrice(40000m)));
        });

        OrderStatus? afterMark = null;
        strategy.At(Scripted.Ms(2500), _ => afterMark = shared!.Status);
        engine.AddData(
        [
            Scripted.Quote(linear, 1000, 50000m, 50000m),
            Scripted.Quote(other, 1100, 1600m, 1600m),
            Scripted.Quote(inverse, 1200, 50000m, 50000m),
            Scripted.Quote(linear, 2000, mark, mark),
            Scripted.Quote(other, 3000, 1499m, 1499m),
        ]);
        engine.Run();

        // At 47400 the USDT equity is 2600 - 2600 = 0 against maintenance of 1185.
        // At 49000 it is 1600 against 1225. Only a surviving ETH bid can fill at 1499.
        Assert.Equal(liquidated ? OrderStatus.Canceled : OrderStatus.Accepted, afterMark);
        Assert.Equal(liquidated ? 1 : 0, venue.Liquidations.Count);
        Assert.Equal(OrderStatus.Accepted, separate!.Status);
        Assert.Equal(liquidated ? OrderStatus.Canceled : OrderStatus.Filled, shared!.Status);
        Assert.Equal(liquidated ? 0m : 0.010m, venue.NetPosition(other.Id));
    }
}
