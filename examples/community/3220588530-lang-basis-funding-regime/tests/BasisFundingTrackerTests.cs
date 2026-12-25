using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Bytex.Community.BasisFundingRegime.Tests;

public sealed class BasisFundingTrackerTests
{
    private static readonly Venue Binance = new("BINANCE");
    private static readonly MarketKey PerpKey = new(new Symbol("BTCUSDT-PERP"), Binance);
    private static readonly MarketKey SpotKey = new(new Symbol("BTCUSDT"), Binance);
    private static readonly CandleSeries PerpSeries = new(PerpKey, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
    private static readonly CandleSeries SpotSeries = new(SpotKey, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    private static BasisFundingRegimeConfig SmallConfig() => new()
    {
        Venue = "BINANCE",
        Assets =
        [
            new AssetPairConfig
            {
                PerpMarketKey = PerpKey,
                PerpCandleSeries = PerpSeries,
                SpotMarketKey = SpotKey,
                SpotCandleSeries = SpotSeries,
            },
        ],
        FastEmaPeriod = 3,
        SlowEmaPeriod = 6,
        DailyAtrPeriod = 2,
        LongBreakoutPeriod = 4,
        ShortBreakoutPeriod = 4,
        ExitChannelPeriod = 3,
        BasisLookbackBars = 12,
        BasisSmoothBars = 2,
        FundingLookbackSettlements = 6,
        FundingFastSettlements = 2,
        MinFundingSettlements = 3,
        MaxSpotStaleMinutes = 65,
    };

    [Fact]
    public void Computes_exact_basis_in_bps_and_rejects_stale_spot_prints()
    {
        BasisFundingTracker tracker = new(SmallConfig());
        long baseMs = 1_704_067_200_000L; // 2024-01-01T00:00:00Z
        UnixNanos t0 = UnixNanos.FromMilliseconds(baseMs + 3_599_999L);

        // Spot = 50000, Perp = 50050 => basis = (50 / 50000) * 10000 = +10.0 bps.
        tracker.OnSpotBar(MakeBar(SpotSeries, 50_000m, t0));
        AssetMarketSnapshot fresh = tracker.OnPerpBar(MakeBar(PerpSeries, 50_050m, t0));

        Assert.True(fresh.HasFreshSpot);
        Assert.Equal(10m, fresh.BasisBps);

        // Advance perp by 2 hours with no new spot bar => exceeds 65-minute freshness bound.
        UnixNanos tStale = UnixNanos.FromMilliseconds(baseMs + 3L * 3_600_000L - 1L);
        AssetMarketSnapshot stale = tracker.OnPerpBar(MakeBar(PerpSeries, 50_100m, tStale));

        Assert.False(stale.HasFreshSpot);
        Assert.False(stale.IsReady);
        Assert.Equal(0m, stale.BasisBps);
    }

    [Fact]
    public void Aggregates_true_24h_daily_atr_and_tracks_funding_zscore()
    {
        BasisFundingTracker tracker = new(SmallConfig());
        long baseMs = 1_704_067_200_000L;

        // Feed 48 hourly bars (2 full 24h blocks) with constant 200-dollar daily range (49900..50100).
        // Funding rates: 0.0001 (1 bps) for 5 settlements, then 0.0005 (5 bps) spike.
        for (int f = 0; f < 5; f++)
        {
            UnixNanos ft = UnixNanos.FromMilliseconds(baseMs + f * 8L * 3_600_000L);
            tracker.OnFundingRate(new FundingRateUpdate(PerpKey, 0.0001m, null, ft, ft));
        }

        UnixNanos spikeTime = UnixNanos.FromMilliseconds(baseMs + 40L * 3_600_000L);
        tracker.OnFundingRate(new FundingRateUpdate(PerpKey, 0.0005m, null, spikeTime, spikeTime));

        AssetMarketSnapshot last = default;
        for (int h = 0; h < 48; h++)
        {
            UnixNanos ts = UnixNanos.FromMilliseconds(baseMs + (h + 1) * 3_600_000L - 1L);
            tracker.OnSpotBar(MakeBar(SpotSeries, 50_000m, ts));
            Bar perp = new(
                PerpSeries,
                new Price(50_000m, 2),
                new Price(50_100m, 2),
                new Price(49_900m, 2),
                new Price(50_025m, 2),
                new Quantity(100m, 3),
                ts,
                ts);
            last = tracker.OnPerpBar(perp);
        }

        Assert.True(last.IsReady);
        Assert.Equal(200m, last.DailyAtr);
        Assert.Equal(5m, last.BasisBps);
        Assert.Equal(3m, last.FastFundingBps); // mean of last 2 settlements: (1 + 5)/2 = 3 bps
        Assert.True(last.FundingZScore > 0.5m);

        tracker.Reset();
        Assert.Equal(0, tracker.FundingCount);
    }

    private static Bar MakeBar(CandleSeries series, decimal close, UnixNanos ts) => new(
        series,
        new Price(close, 2),
        new Price(close + 10m, 2),
        new Price(close - 10m, 2),
        new Price(close, 2),
        new Quantity(100m, 3),
        ts,
        ts);
}
