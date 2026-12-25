using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Indicators;

namespace Bytex.Community.BasisFundingRegime;

/// <summary>
/// Immutable per-bar snapshot of spot-perpetual basis, realized funding crowding, trend, and daily volatility.
/// </summary>
public readonly record struct AssetMarketSnapshot(
    bool IsReady,
    bool HasFreshSpot,
    UnixNanos Timestamp,
    decimal PerpClose,
    decimal SpotClose,
    decimal BasisBps,
    decimal SmoothedBasisBps,
    decimal BasisZScore,
    decimal LatestFundingBps,
    decimal FastFundingBps,
    decimal FundingZScore,
    decimal FastEma,
    decimal SlowEma,
    decimal DailyAtr,
    decimal LongBreakoutUpper,
    decimal ShortBreakoutLower,
    decimal ExitUpper,
    decimal ExitLower,
    decimal NormalizedTrend);

/// <summary>
/// Tracks spot bars, perpetual bars, aggregated 24-hour Wilder ATR, and realized 8-hour funding settlements
/// for one asset pair. Enforces spot freshness so stale cross-market prints never fabricate basis dislocations.
/// </summary>
public sealed class BasisFundingTracker
{
    private const decimal BpsMultiplier = 10_000m;
    private const int HoursPerDay = 24;

    private readonly ExponentialMovingAverage _fastEma;
    private readonly ExponentialMovingAverage _slowEma;
    private readonly AverageTrueRange _dailyAtr;
    private readonly DonchianChannel _longBreakoutChannel;
    private readonly DonchianChannel _shortBreakoutChannel;
    private readonly DonchianChannel _exitChannel;
    private readonly RollingDecimalStats _basisWindow;
    private readonly ExponentialMovingAverage _basisSmooth;
    private readonly RollingDecimalStats _fundingLongWindow;
    private readonly RollingDecimalStats _fundingFastWindow;
    private readonly int _minFundingSettlements;
    private readonly long _maxSpotStaleNanos;

    private bool _hasSpot;
    private decimal _latestSpotClose;
    private UnixNanos _latestSpotTime;
    private decimal _latestFundingRate;
    private int _fundingCount;

    // 24-hour block aggregator for true daily volatility (avoids mistaking 1h bar noise for daily swing range).
    private int _dayBarCount;
    private decimal _dayHigh;
    private decimal _dayLow;

    public BasisFundingTracker(BasisFundingRegimeConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _fastEma = new ExponentialMovingAverage(config.FastEmaPeriod);
        _slowEma = new ExponentialMovingAverage(config.SlowEmaPeriod);
        _dailyAtr = new AverageTrueRange(config.DailyAtrPeriod);
        _longBreakoutChannel = new DonchianChannel(config.LongBreakoutPeriod, excludeCurrent: true);
        _shortBreakoutChannel = new DonchianChannel(config.ShortBreakoutPeriod, excludeCurrent: true);
        _exitChannel = new DonchianChannel(config.ExitChannelPeriod, excludeCurrent: true);
        _basisWindow = new RollingDecimalStats(config.BasisLookbackBars);
        _basisSmooth = new ExponentialMovingAverage(config.BasisSmoothBars);
        _fundingLongWindow = new RollingDecimalStats(config.FundingLookbackSettlements);
        _fundingFastWindow = new RollingDecimalStats(config.FundingFastSettlements);
        _minFundingSettlements = config.MinFundingSettlements;
        _maxSpotStaleNanos = config.MaxSpotStaleMinutes * UnixNanos.NanosPerMinute;
    }

    public int FundingCount => _fundingCount;

    public void OnSpotBar(Bar bar)
    {
        if (bar.IsRevision || bar.Close.Value <= 0m)
        {
            return;
        }

        _latestSpotClose = bar.Close.Value;
        _latestSpotTime = bar.EventTime;
        _hasSpot = true;
    }

    public void OnFundingRate(FundingRateUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        _latestFundingRate = update.Rate;
        _fundingLongWindow.Add(update.Rate);
        _fundingFastWindow.Add(update.Rate);
        _fundingCount++;
    }

    public AssetMarketSnapshot OnPerpBar(Bar bar)
    {
        _fastEma.Update(bar);
        _slowEma.Update(bar);
        _longBreakoutChannel.Update(bar);
        _shortBreakoutChannel.Update(bar);
        _exitChannel.Update(bar);

        UpdateDailyAtr(bar);

        bool hasFreshSpot = _hasSpot
            && _latestSpotClose > 0m
            && Math.Abs(bar.EventTime.Value - _latestSpotTime.Value) <= _maxSpotStaleNanos;

        decimal basisBps = 0m;
        decimal smoothedBasisBps = 0m;
        decimal basisZScore = 0m;

        if (hasFreshSpot)
        {
            basisBps = ((bar.Close.Value - _latestSpotClose) / _latestSpotClose) * BpsMultiplier;
            _basisSmooth.UpdateRaw(basisBps);
            smoothedBasisBps = _basisSmooth.Value;
            _basisWindow.Add(smoothedBasisBps);
            basisZScore = _basisWindow.IsFull ? _basisWindow.ZScore(smoothedBasisBps) : 0m;
        }

        decimal latestFundingBps = _latestFundingRate * BpsMultiplier;
        decimal fastFundingRate = _fundingFastWindow.Count > 0 ? _fundingFastWindow.Mean : 0m;
        decimal fastFundingBps = fastFundingRate * BpsMultiplier;
        decimal fundingZScore = _fundingCount >= _minFundingSettlements
            ? _fundingLongWindow.ZScore(fastFundingRate)
            : 0m;

        decimal normalizedTrend = _dailyAtr.IsInitialized && _dailyAtr.Value > 0m
            ? (_fastEma.Value - _slowEma.Value) / _dailyAtr.Value
            : 0m;

        bool isReady = hasFreshSpot
            && _fastEma.IsInitialized
            && _slowEma.IsInitialized
            && _dailyAtr.IsInitialized
            && _dailyAtr.Value > 0m
            && _longBreakoutChannel.IsInitialized
            && _shortBreakoutChannel.IsInitialized
            && _exitChannel.IsInitialized
            && _basisSmooth.IsInitialized
            && _basisWindow.IsFull
            && _fundingCount >= _minFundingSettlements;

        return new AssetMarketSnapshot(
            IsReady: isReady,
            HasFreshSpot: hasFreshSpot,
            Timestamp: bar.EventTime,
            PerpClose: bar.Close.Value,
            SpotClose: hasFreshSpot ? _latestSpotClose : 0m,
            BasisBps: basisBps,
            SmoothedBasisBps: smoothedBasisBps,
            BasisZScore: basisZScore,
            LatestFundingBps: latestFundingBps,
            FastFundingBps: fastFundingBps,
            FundingZScore: fundingZScore,
            FastEma: _fastEma.Value,
            SlowEma: _slowEma.Value,
            DailyAtr: _dailyAtr.Value,
            LongBreakoutUpper: _longBreakoutChannel.Upper,
            ShortBreakoutLower: _shortBreakoutChannel.Lower,
            ExitUpper: _exitChannel.Upper,
            ExitLower: _exitChannel.Lower,
            NormalizedTrend: normalizedTrend);
    }

    private void UpdateDailyAtr(Bar bar)
    {
        if (_dayBarCount == 0)
        {
            _dayHigh = bar.High.Value;
            _dayLow = bar.Low.Value;
        }
        else
        {
            if (bar.High.Value > _dayHigh)
            {
                _dayHigh = bar.High.Value;
            }

            if (bar.Low.Value < _dayLow)
            {
                _dayLow = bar.Low.Value;
            }
        }

        _dayBarCount++;
        if (_dayBarCount >= HoursPerDay)
        {
            _dailyAtr.Update(_dayHigh, _dayLow, bar.Close.Value);
            _dayBarCount = 0;
        }
    }

    public void Reset()
    {
        _fastEma.Reset();
        _slowEma.Reset();
        _dailyAtr.Reset();
        _longBreakoutChannel.Reset();
        _shortBreakoutChannel.Reset();
        _exitChannel.Reset();
        _basisWindow.Reset();
        _basisSmooth.Reset();
        _fundingLongWindow.Reset();
        _fundingFastWindow.Reset();
        _hasSpot = false;
        _latestSpotClose = 0m;
        _latestSpotTime = default;
        _latestFundingRate = 0m;
        _fundingCount = 0;
        _dayBarCount = 0;
        _dayHigh = 0m;
        _dayLow = 0m;
    }
}
