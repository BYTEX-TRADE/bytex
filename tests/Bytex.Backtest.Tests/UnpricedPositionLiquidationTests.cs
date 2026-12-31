using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

/// <summary>
/// A venue that forgot its prices (a restored or resumed sandbox) hears them again one instrument at a time. Until it
/// has heard all of them it cannot say what a cross-margin account is worth.
/// </summary>
public sealed class UnpricedPositionLiquidationTests
{
    private static CryptoPerpetual EthPerp() => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("ETHUSDT-PERP"), TestInstruments.Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.ETH,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 1,
        SizePrecision = 3,
        PriceIncrement = new Price(0.1m, 1),
        SizeIncrement = new Quantity(0.001m, 3),
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
    });

    [Fact]
    public void A_healthy_cross_margin_account_is_not_liquidated_while_one_of_its_positions_has_no_price_yet()
    {
        CryptoPerpetual eth = EthPerp();
        using SimHarness sim = SimHarness.Perp(new SimOptions
        {
            StartingBalances = [new Money(1_000m, Currencies.USDT)],
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        });
        sim.Engine.AddInstrument(eth);
        sim.Engine.AddData([Scripted.Quote(eth, 1000, 3_000m, 3_000m)]);
        sim.Quote(1000, 50_000m, 50_000m)
            .At(1500, s =>
            {
                s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(0.1m)));
                s.Submit(s.Orders.Market(eth.Id, OrderSide.Buy, eth.MakeQuantity(1m)));
            });
        // BTC is up 1 000, so equity is 1 000 + 1 000 - 1 100 = 900 against a small maintenance figure.
        sim.Engine.AddData([Scripted.Quote(eth, 3000, 1_900m, 1_900m)]);
        sim.Quote(2000, 60_000m, 60_000m)
            .At(2500, _ => sim.Exchange.ForgetMarket());
        sim.Run();

        Assert.Empty(sim.Exchange.Liquidations);
        Assert.Equal(1m, sim.Exchange.NetPosition(eth.Id));
        Assert.Equal(0.1m, sim.Exchange.NetPosition(sim.Id));
        Assert.Equal(1_000m, sim.Balance(Currencies.USDT));
    }
}
