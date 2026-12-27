using Bytex.Community.FundingReversion.Prep;
using Bytex.Core.Model;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Bytex.Community.FundingReversion.Tests;

public sealed class TradePlanTests
{
    private static FundingReversionConfig Settings => new()
    {
        MarketKey = Binance2025.Contract.Id,
        CandleSeries = Binance2025.Series,
        RiskFraction = 0.01m,
        RetestAtr = 0.2m,
        StopAtr = 2m,
    };

    private static TradePlan? Long(FundingReversionConfig config, decimal equity = 10_000m,
        decimal atr = 100m, CryptoPerpetual? contract = null) =>
        TradePlan.Create(config, contract ?? Binance2025.Contract, OrderSide.Buy, equity, 10_000m + 0.2m * atr, 10_300m, atr);

    [Fact]
    public void RiskIncludesFeesAndFallsWithHigherVolatility()
    {
        TradePlan plan = Assert.IsType<TradePlan>(Long(Settings));
        Assert.Equal(10_000m, plan.Entry.Value);
        Assert.Equal(9_800m, plan.Stop.Value);
        Assert.Equal(10_300m, plan.Target.Value);
        // 200 stop distance + 2 maker + 4.90 taker. 0.484 BTC would cost 100.1396 USDT.
        Assert.Equal(0.483m, plan.Size.Value);
        Assert.Equal(0.245m, Long(Settings, atr: 200m)!.Size.Value); // 100 / (400 + 2 + 4.8)
        Assert.Equal(0.241m, Long(Settings, equity: 5_000m)!.Size.Value);
    }

    [Fact]
    public void SmallerOfNotionalAndEquityCapsBindsIndependently()
    {
        Assert.Equal(0.15m, Long(Settings with { MaxNotional = 1_507m })!.Size.Value);
        Assert.Equal(0.2m, Long(Settings with { MaxLeverage = 0.2m })!.Size.Value);
        Assert.Null(Long(Settings with { MaxNotional = 99.99m }));
        Assert.Null(Long(Settings with { MaxNotional = 9.99m })); // less than one lot
        Assert.Null(Long(Settings, equity: 0m));
        Assert.Null(Long(Settings, atr: 0m));
        Assert.Null(Long(Settings, atr: 0.01m)); // the retest rounds back to the close
        Assert.Null(Long(Settings, atr: 6_000m)); // nonpositive stop
    }

    [Fact]
    public void RoundedDivisionCannotTurnAnAlmostAffordableLotIntoAnOrder()
    {
        decimal cap = 2_000m - 0.0000000000000000000000001m;
        Assert.Equal(0.2m, cap / 10_000m); // the shortfall is below the quotient's resolution
        TradePlan plan = Assert.IsType<TradePlan>(Long(Settings with { MaxNotional = cap }));
        Assert.Equal(0.199m, plan.Size.Value);
        Assert.True(plan.Entry.Value * plan.Size.Value <= cap);
    }

    [Fact]
    public void NonPowerOfTenLotsAndContractLimitsAreRespected()
    {
        var spec = new InstrumentSpec
        {
            Id = Settings.MarketKey,
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            BaseCurrency = Currencies.BTC,
            QuoteCurrency = Currencies.USDT,
            PricePrecision = 2,
            SizePrecision = 3,
            PriceIncrement = new Price(0.25m, 2),
            SizeIncrement = new Quantity(0.025m, 3),
            MinQuantity = new Quantity(0.050m, 3),
            Multiplier = new Quantity(2m, 0),
        };

        // One contract represents 2 BTC. A cap just under 0.25 contracts must floor to 0.225.
        var contract = new CryptoPerpetual(spec);
        Assert.Equal(0.225m, Long(Settings with { MaxNotional = 4_999.99999999m }, contract: contract)!.Size.Value);
        Assert.Null(Long(Settings with { MaxNotional = 999m }, contract: contract));
        Assert.Equal(0.175m, Long(Settings, contract: new CryptoPerpetual(spec with { MaxQuantity = new Quantity(0.175m, 3) }))!.Size.Value);
        Assert.Equal(0.125m, Long(Settings, contract: new CryptoPerpetual(spec with { MaxNotional = new Money(2_500m, Currencies.USDT) }))!.Size.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BreakevenCoversFeesAndTrailingCannotLoosenOrCrossTheMarket(bool isLong)
    {
        int direction = isLong ? 1 : -1;
        Price? Tighten(decimal move, decimal locked) => TradePlan.Tighten(Settings, Binance2025.Contract, isLong,
            10_000m, 100m, 10_000m + direction * move, 10_000m + direction * locked);

        Assert.Null(Tighten(99.9m, -200m));
        // 10000 * 1.0002 / 0.9995 rounded up, or 10000 * 0.9998 / 1.0005 rounded down.
        Assert.Equal(isLong ? 10_007.1m : 9_993.0m, Tighten(100m, -200m)!.Value.Value);
        Assert.Equal(10_000m + direction * 175m, Tighten(300m, 10m)!.Value.Value);
        Assert.Null(Tighten(250m, 175m));
        Assert.Null(Tighten(300m, 175m));
        Assert.Null(TradePlan.Tighten(Settings, Binance2025.Contract, isLong, 10_000m, 1m,
            10_000m + direction * 2m, 10_000m - direction * 2m));
    }
}
