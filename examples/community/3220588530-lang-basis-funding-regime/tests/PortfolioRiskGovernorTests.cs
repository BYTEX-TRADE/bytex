using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Bytex.Community.BasisFundingRegime.Tests;

public sealed class PortfolioRiskGovernorTests
{
    private static readonly Venue Binance = new("BINANCE");
    private static readonly MarketKey BtcPerp = new(new Symbol("BTCUSDT-PERP"), Binance);
    private static readonly MarketKey BtcSpot = new(new Symbol("BTCUSDT"), Binance);

    private static BasisFundingRegimeConfig CreateConfig() => new()
    {
        Venue = "BINANCE",
        Assets =
        [
            new AssetPairConfig
            {
                PerpMarketKey = BtcPerp,
                PerpCandleSeries = new CandleSeries(BtcPerp, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last)),
                SpotMarketKey = BtcSpot,
                SpotCandleSeries = new CandleSeries(BtcSpot, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last)),
            },
        ],
        RiskPerTradeFraction = 0.01m,
        MaxAssetExposureFraction = 0.35m,
        MaxPortfolioGrossExposureFraction = 0.90m,
        MaxConcurrentPositions = 3,
        SoftDrawdownFraction = 0.08m,
        DeepDrawdownFraction = 0.16m,
        DailyLossLimitFraction = 0.04m,
        StopOutCooldownHours = 24,
    };

    private static CryptoPerpetual CreateInstrument() => new(new InstrumentSpec
    {
        Id = BtcPerp,
        RawSymbol = new Symbol("BTCUSDT"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currencies.BTC,
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.10m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MinQuantity = new Quantity(0.001m, 3),
        MinNotional = new Money(100m, Currencies.USDT),
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
        MarginSource = MarginSource.VenueWideDefault,
    });

    [Fact]
    public void Inverse_volatility_sizing_respects_risk_budget_and_exposure_caps()
    {
        PortfolioRiskGovernor gov = new(CreateConfig());
        Instrument inst = CreateInstrument();
        UnixNanos t0 = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        gov.UpdateEquity(t0, 100_000m);

        // Risk budget = 1% * 100,000 = 1,000 USDT; stopDistance = 4,000 => rawQty = 0.250 BTC (notional 25,000 <= 35,000 cap).
        Quantity? qty = gov.CalculateOrderQuantity(inst, entryPrice: 100_000m, stopDistance: 4_000m, currentEquity: 100_000m, currentPortfolioGrossNotional: 0m);
        Assert.NotNull(qty);
        Assert.Equal(0.250m, qty!.Value.Value);

        // Tight stop = 1,000 => rawQty = 1.0 BTC (100,000 notional), must clamp to 35% asset cap = 0.350 BTC.
        Quantity? capped = gov.CalculateOrderQuantity(inst, entryPrice: 100_000m, stopDistance: 1_000m, currentEquity: 100_000m, currentPortfolioGrossNotional: 0m);
        Assert.NotNull(capped);
        Assert.Equal(0.350m, capped!.Value.Value);

        // Existing gross exposure = 80,000 => only 10,000 remaining under 90% gross cap => 0.100 BTC.
        Quantity? grossCapped = gov.CalculateOrderQuantity(inst, entryPrice: 100_000m, stopDistance: 1_000m, currentEquity: 100_000m, currentPortfolioGrossNotional: 80_000m);
        Assert.NotNull(grossCapped);
        Assert.Equal(0.100m, grossCapped!.Value.Value);
    }

    [Fact]
    public void Progressive_drawdown_throttling_and_daily_loss_pause_behave_as_specified()
    {
        PortfolioRiskGovernor gov = new(CreateConfig());
        UnixNanos day1 = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 1, 0, 0, TimeSpan.Zero));
        UnixNanos day1Later = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 12, 0, 0, TimeSpan.Zero));
        UnixNanos day2 = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 2, 1, 0, 0, TimeSpan.Zero));
        UnixNanos day3 = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 3, 1, 0, 0, TimeSpan.Zero));

        Assert.Equal(PortfolioRiskState.Normal, gov.UpdateEquity(day1, 100_000m));

        // 5% drop in a single UTC day breaches 4% daily loss limit => halted for rest of UTC day.
        Assert.Equal(PortfolioRiskState.HaltedDailyLoss, gov.UpdateEquity(day1Later, 95_000m));
        Assert.False(gov.CanOpenNewPosition(BtcPerp, day1Later, 0));

        // Next UTC day at 91,000 => daily loss resets, 9% drawdown from 100k peak => SoftDrawdownThrottle (0.65x).
        Assert.Equal(PortfolioRiskState.SoftDrawdownThrottle, gov.UpdateEquity(day2, 91_000m));
        Assert.Equal(0.65m, gov.RiskThrottleScale);
        Assert.True(gov.CanOpenNewPosition(BtcPerp, day2, 0));

        // Day 3 at 83,000 (17% drawdown, only -8.8% on day3 -> test gradual drop by resetting day3 start first).
        gov.UpdateEquity(day3, 90_000m);
        UnixNanos day4 = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 4, 1, 0, 0, TimeSpan.Zero));
        Assert.Equal(PortfolioRiskState.DeepDrawdownThrottle, gov.UpdateEquity(day4, 83_000m));
        Assert.Equal(0.40m, gov.RiskThrottleScale);
    }

    [Fact]
    public void Stop_out_cooldown_blocks_reentry_until_window_expires()
    {
        PortfolioRiskGovernor gov = new(CreateConfig());
        UnixNanos t0 = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        gov.UpdateEquity(t0, 100_000m);
        gov.RecordStopOut(BtcPerp, t0);

        UnixNanos t23h = new(t0.Value + 23L * UnixNanos.NanosPerHour);
        UnixNanos t24h = new(t0.Value + 24L * UnixNanos.NanosPerHour);
        Assert.False(gov.CanOpenNewPosition(BtcPerp, t23h, 0));
        Assert.True(gov.CanOpenNewPosition(BtcPerp, t24h, 0));
    }

    [Fact]
    public void FormatStatus_uses_invariant_culture_under_comma_decimal_locale()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = comma;

            PortfolioRiskGovernor gov = new(CreateConfig());
            gov.UpdateEquity(UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero)), 100_000m);
            string status = gov.FormatStatus();

            Assert.Contains("scale=1.00", status, StringComparison.Ordinal);
            Assert.Contains("peak=100000.00", status, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
