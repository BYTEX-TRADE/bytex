using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

// A linear perpetual quoted in one currency and settled (margined) in another - OKX's USDC-margined BTC-USD_UM
// contracts, Bybit/KuCoin contracts whose settleCoin differs from quoteCoin. Margin and fees belong to the
// settlement currency, the one the account holds; the simulator and the account model work them out in the quote
// currency instead, because both go through Instrument.NotionalValue, which is always in QuoteCurrency.
public sealed class SettlementCurrencyMarginTests
{
    private static CryptoPerpetual UsdcSettled() => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("BTCUSD-UM-PERP"), TestInstruments.Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USD,
        BaseCurrency = Currencies.BTC,
        SettlementCurrency = Currencies.USDC,
        PricePrecision = 1,
        SizePrecision = 3,
        PriceIncrement = new Price(0.1m, 1),
        SizeIncrement = new Quantity(0.001m, 3),
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
    });

    [Fact(Skip = "BUG: #779 - margin and fees are worked out in the quote currency, not the settlement currency")]
    public void Initial_margin_is_required_in_the_settlement_currency_not_the_quote_currency()
    {
        using SimHarness sim = SimHarness.For(UsdcSettled(), new SimOptions
        {
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDC)],
            DefaultLeverage = 10m,
            Liquidate = false,
            BypassRisk = true, // isolate the simulated venue's own check
        });

        MarketOrder order = null!;
        sim.Quote(1_000, 50_000.0m, 50_000.0m, size: 100m)
            .At(1_500, s => order = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2_000, 50_000.0m, 50_000.0m, size: 100m)
            .Run();

        // 1 BTC at 50 000 at 10x needs 5 000 of margin, against 100 000 USDC of collateral.
        Assert.True(
            order.Status == OrderStatus.Filled,
            "a 5 000 margin order against 100 000 USDC was not filled: " + SimHarness.EventNames(order)
            + " " + string.Join("; ", order.Events.OfType<OrderRejected>().Select(r => r.Reason)));
    }

    [Fact(Skip = "BUG: #779 - margin and fees are worked out in the quote currency, not the settlement currency")]
    public void Commission_is_charged_in_the_settlement_currency_the_account_holds()
    {
        // The account also holds the quote currency, so the venue's margin check passes and the fill happens; what
        // is left to see is which balance the fee comes out of.
        using SimHarness sim = SimHarness.For(UsdcSettled(), new SimOptions
        {
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDC), new Money(100_000m, Currencies.USD)],
            DefaultLeverage = 10m,
            Liquidate = false,
            BypassRisk = true,
        });

        MarketOrder order = null!;
        sim.Quote(1_000, 50_000.0m, 50_000.0m, size: 100m)
            .At(1_500, s => order = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2_000, 50_000.0m, 50_000.0m, size: 100m)
            .Run();

        OrderFilled fill = sim.SingleFill(order);

        // Taker 0.05 % of 50 000 = 25, and it is the USDC collateral that pays it.
        Assert.Equal(Currencies.USDC, fill.Commission.Currency);
        Assert.Equal(100_000m - 25m, sim.Balance(Currencies.USDC));
        Assert.Equal(100_000m, sim.Balance(Currencies.USD));
    }
}
