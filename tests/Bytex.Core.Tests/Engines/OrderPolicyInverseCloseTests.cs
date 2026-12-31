using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

public sealed class OrderPolicyInverseCloseTests
{
    private static readonly CryptoPerpetual s_inverse = new(new InstrumentSpec
    {
        Id = TestIds.BtcPerp,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USD,
        BaseCurrency = Currencies.BTC,
        SettlementCurrency = Currencies.BTC,
        IsInverse = true,
        Multiplier = new Quantity(100m, 0),
        PricePrecision = 2,
        SizePrecision = 0,
        PriceIncrement = new Price(.01m, 2),
        SizeIncrement = new Quantity(1m, 0),
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReduceOnlyMarketCloseOfAnInversePositionNeedsNoCachedPrice(bool namesPosition)
    {
        RiskHarness h = new();
        h.Cache.AddInstrument(s_inverse);
        h.Cache.AddAccount(new MarginAccount(TestEvents.MarginState(TestIds.BybitAccount, (Currencies.BTC, 1m, 0m))));
        var position = h.AddPosition(s_inverse, OrderSide.Buy, "100", "50000.00");
        MarketOrder close = TestOrders.Market("close", s_inverse.Id, OrderSide.Sell, "100", reduceOnly: true);

        h.Bus.Send(Endpoints.OrderPolicyExecute, new SubmitOrder(close.ModuleHostId, close.StrategyId, close,
            namesPosition ? position.Id : null, null, null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Empty(h.Denied);
        Assert.Single(h.Forwarded);
    }

    [Fact]
    public void InverseEntryWithoutAPriceIsStillDeniedOnMargin()
    {
        RiskHarness h = new();
        h.Cache.AddInstrument(s_inverse);
        h.Cache.AddAccount(new MarginAccount(TestEvents.MarginState(TestIds.BybitAccount, (Currencies.BTC, 1m, 0m))));

        h.Submit(TestOrders.Market("entry", s_inverse.Id, OrderSide.Buy, "100"));

        Assert.Equal("NOTIONAL_UNAVAILABLE", Assert.Single(h.Denied).Reason);
    }
}
