using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using static Bytex.Core.Tests.Model.ModelFixtures;

namespace Bytex.Core.Tests.Model;

public class NegativePriceCostTests
{
    // Two 1,000-unit contracts at -20 USD have a signed value of -40,000 USD.
    private static readonly FuturesContract _future = new(EsFutureSpec() with
    {
        Id = MarketKey.Parse("bx-market:v2/SIM/OIL"),
        AssetClass = AssetClass.Commodity,
        PriceIncrement = Price.Parse("0.01"),
        Multiplier = Quantity.Parse("1000"),
        MakerFee = -0.0001m,
        TakerFee = 0.0005m,
        MarginInit = 0.10m,
        MarginMaint = 0.05m,
    }, "OIL", T0, At(3600));

    private static readonly Quantity _size = Quantity.Parse("2");
    private static readonly Price _price = Price.Parse("-20.00");

    [Theory]
    [InlineData(LiquiditySide.Taker, 20)] // 5 bps on 40,000
    [InlineData(LiquiditySide.Maker, -4)] // 1 bp rebate
    public void The_rate_determines_the_sign_of_a_fee(LiquiditySide side, int dollars)
    {
        Assert.Equal(new Money(-40_000m, Currencies.USD), _future.NotionalValue(_size, _price));
        Assert.Equal(new Money(dollars, Currencies.USD), _future.CalculateCommission(_size, _price, side));
    }

    [Fact]
    public void Instrument_margins_use_the_size_of_the_exposure()
    {
        Assert.Equal(new Money(4_000m, Currencies.USD), _future.CalculateInitialMargin(_size, _price));
        Assert.Equal(new Money(2_000m, Currencies.USD), _future.CalculateMaintenanceMargin(_size, _price));
    }

    [Fact]
    public void Flat_margin_includes_the_leverage_floor_at_negative_prices()
    {
        MarginRequest request = new(_future, _size, _price, 5m);

        // 1/5 exceeds 10%, maintenance stays at 5%.
        Assert.Equal(new Money(8_000m, Currencies.USD), RateMarginModel.Default.Initial(request));
        Assert.Equal(new Money(2_000m, Currencies.USD), RateMarginModel.Default.Maintenance(request));
    }

    [Fact]
    public void Tiered_margin_charges_the_applicable_rates_on_absolute_exposure()
    {
        MarginRequest request = new(_future, _size, _price, 10m);
        TieredMarginModel model = new([new MarginTier(0m, 0.10m, 0.05m), new MarginTier(30_000m, 0.15m, 0.075m)]);

        // The 40,000 exposure is in the second tier for both requirements.
        Assert.Equal(new Money(6_000m, Currencies.USD), model.Initial(request));
        Assert.Equal(new Money(3_000m, Currencies.USD), model.Maintenance(request));
    }
}
