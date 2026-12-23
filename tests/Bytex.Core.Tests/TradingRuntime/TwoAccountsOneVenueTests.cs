using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Trading;
using Bytex.Core.TradingRuntime;
using Bytex.Core.Timing;
using CoreTradingRuntime = Bytex.Core.TradingRuntime.TradingRuntime;

namespace Bytex.Core.Tests.TradingRuntime;

// Why: one venue can carry two execution clients, each for its own account (Binance spot and USD-M futures are
// both BINANCE). A command without a client id goes to the first client registered for the venue, so the account
// the venue's checks and sizing read has to be that client's account, not whichever account reported last.
public class TwoAccountsOneVenueTests
{
    private static readonly MarketKey BinancePerp = new(new Symbol("BTCUSDT-PERP"), TestIds.Binance);

    private static CryptoPerpetual Perp() => new(new InstrumentSpec
    {
        Id = BinancePerp,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currencies.BTC,
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
    });

    [Fact]
    public void Unrouted_order_is_checked_against_the_account_of_the_client_it_goes_to()
    {
        TestClock clock = new(TestOrders.T0);
        using CoreTradingRuntime runtime = new(new TradingRuntimeConfig { ModuleHostId = TestIds.ModuleHost, OrderPolicy = new OrderPolicyConfig(), InstanceId = "test" }, clock);
        RecordingExecutionClient futures = new(runtime.Services, TestIds.Binance, clientId: "BINANCE-FUTURES", accountType: AccountType.Margin, accountId: "BINANCE-USDMFUTURES");
        RecordingExecutionClient spot = new(runtime.Services, TestIds.Binance, clientId: "BINANCE-SPOT", accountType: AccountType.Cash, accountId: "BINANCE-SPOT");
        runtime.AddExecutionClient(futures);
        runtime.AddExecutionClient(spot);
        runtime.Cache.AddInstrument(Perp());
        ProbeStrategy strategy = new(new StrategyConfig { StrategyId = TestIds.Strategy });
        runtime.ModuleHost.AddStrategy(strategy);
        runtime.Start();

        // A node connects its clients in order, so the futures account reports first and the spot account last.
        futures.EmitAccountState(AccountBalance.Of(Money.Parse("10000 USDT"), Money.Parse("0 USDT")));
        spot.EmitAccountState(AccountBalance.Of(Money.Parse("100 USDT"), Money.Parse("0 USDT")));

        // A short of 0.010 BTCUSDT-PERP at 50,000 posts 0.010 * 50,000 * 5% = 25 USDT of margin on the futures
        // account (10,000 USDT free). The spot account, which holds no BTC, has nothing to do with it.
        LimitOrder order = strategy.Factory.Limit(BinancePerp, OrderSide.Sell, Quantity.Parse("0.010"), Price.Parse("50000.00"));
        strategy.DoSubmit(order);

        Assert.Null(order.Events.OfType<OrderDenied>().FirstOrDefault()?.Reason);
        Assert.Single(futures.Received<SubmitOrder>());
        Assert.Empty(spot.Commands);
        Assert.Equal(new AccountId("BINANCE-USDMFUTURES"), runtime.Cache.AccountForVenue(TestIds.Binance)?.Id);
    }
}
