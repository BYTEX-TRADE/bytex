using System.Globalization;
using Bytex.Core.Model.Data;

namespace Renxlice.VpinKellyGuard;

/// <summary>
/// Pure fixed-point Volume-Synchronized Probability of Informed Trading (VPIN) estimator
/// operating in volume time (Easley, Lopez de Prado, &amp; O'Hara, 2012) using deterministic
/// Bulk Volume Classification (BVC) without floating-point arithmetic.
/// </summary>
public sealed class VpinVolumeClock
{
    private readonly decimal _bucketVolume;
    private readonly int _windowBuckets;
    private readonly decimal _bvcSteepness;
    private readonly int _recentBuckets;

    private readonly decimal[] _absImbalances;
    private readonly decimal[] _signedImbalances;

    private int _writeIndex;
    private int _filledWindowCount;
    private long _completedBuckets;

    private decimal _currentBucketVolume;
    private decimal _currentBuyVolume;
    private decimal _currentSellVolume;
    private decimal _previousClose;

    public VpinVolumeClock(decimal bucketVolume, int windowBuckets = 50, decimal bvcSteepness = 2.0m, int recentBuckets = 5)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(bucketVolume, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThan(windowBuckets, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(bvcSteepness, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThan(recentBuckets, 1);

        _bucketVolume = bucketVolume;
        _windowBuckets = windowBuckets;
        _bvcSteepness = bvcSteepness;
        _recentBuckets = Math.Min(recentBuckets, windowBuckets);

        _absImbalances = new decimal[windowBuckets];
        _signedImbalances = new decimal[windowBuckets];
    }

    public decimal BucketVolume => _bucketVolume;

    public int WindowBuckets => _windowBuckets;

    public long CompletedBuckets => _completedBuckets;

    public bool HasInputs { get; private set; }

    public bool IsInitialized => _filledWindowCount >= _windowBuckets;

    /// <summary>Current VPIN toxicity score in [0, 1] once initialized.</summary>
    public decimal Value { get; private set; }

    /// <summary>Rolling window signed order-flow imbalance in [-1, 1] (+ buying, - selling).</summary>
    public decimal SignedFlowImbalance { get; private set; }

    /// <summary>Short-horizon signed order-flow imbalance across the most recent completed volume buckets in [-1, 1].</summary>
    public decimal RecentSignedFlow { get; private set; }

    /// <summary>
    /// Classifies the buy-initiated volume fraction of a bar in (0, 1) using pure fixed-point
    /// bounded intrabar body displacement blended with ATR-normalized close-to-close return.
    /// </summary>
    public decimal ClassifyBuyFraction(decimal open, decimal high, decimal low, decimal close, decimal previousClose, decimal atr)
    {
        decimal range = high - low;
        decimal bodyPressure = range > 0m
            ? DecimalMath.Clamp((close - open) / range, -1m, 1m)
            : 0m;

        decimal signal;
        if (previousClose > 0m && atr > 0m)
        {
            decimal returnPressure = DecimalMath.Clamp((close - previousClose) / (2m * atr), -1m, 1m);
            signal = (0.6m * bodyPressure) + (0.4m * returnPressure);
        }
        else
        {
            signal = bodyPressure;
        }

        decimal scaled = _bvcSteepness * signal;
        decimal buyFraction = 0.5m + (0.5m * (scaled / (1m + Math.Abs(scaled))));
        return DecimalMath.Clamp(buyFraction, 0m, 1m);
    }

    public void Update(Bar bar, decimal atr) =>
        Update(bar.Open.Value, bar.High.Value, bar.Low.Value, bar.Close.Value, bar.Volume.Value, atr);

    public void Update(decimal open, decimal high, decimal low, decimal close, decimal volume, decimal atr)
    {
        decimal buyFraction = ClassifyBuyFraction(open, high, low, close, _previousClose, atr);
        _previousClose = close;
        HasInputs = true;

        if (volume <= 0m)
        {
            return;
        }

        decimal remaining = volume;
        while (remaining > 0m)
        {
            decimal capacity = _bucketVolume - _currentBucketVolume;
            decimal take = remaining < capacity ? remaining : capacity;

            decimal buyTake = take * buyFraction;
            decimal sellTake = take - buyTake;

            _currentBuyVolume += buyTake;
            _currentSellVolume += sellTake;
            _currentBucketVolume += take;
            remaining -= take;

            if (_currentBucketVolume >= _bucketVolume)
            {
                decimal signed = _currentBuyVolume - _currentSellVolume;
                decimal abs = Math.Abs(signed);

                _absImbalances[_writeIndex] = abs;
                _signedImbalances[_writeIndex] = signed;

                _writeIndex = (_writeIndex + 1) % _windowBuckets;
                if (_filledWindowCount < _windowBuckets)
                {
                    _filledWindowCount++;
                }

                _completedBuckets++;
                _currentBucketVolume = 0m;
                _currentBuyVolume = 0m;
                _currentSellVolume = 0m;

                RecomputeMetrics();
            }
        }
    }

    public void Reset()
    {
        Array.Clear(_absImbalances);
        Array.Clear(_signedImbalances);
        _writeIndex = 0;
        _filledWindowCount = 0;
        _completedBuckets = 0;
        _currentBucketVolume = 0m;
        _currentBuyVolume = 0m;
        _currentSellVolume = 0m;
        _previousClose = 0m;
        HasInputs = false;
        Value = 0m;
        SignedFlowImbalance = 0m;
        RecentSignedFlow = 0m;
    }

    public string FormatStatus() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"VPIN={Value:F4} OFI={SignedFlowImbalance:F4} RecentOFI={RecentSignedFlow:F4} Buckets={_completedBuckets}");

    private void RecomputeMetrics()
    {
        if (_filledWindowCount == 0)
        {
            Value = 0m;
            SignedFlowImbalance = 0m;
            RecentSignedFlow = 0m;
            return;
        }

        // Re-summing directly over the bounded ring eliminates cumulative rounding drift.
        decimal totalAbs = 0m;
        decimal totalSigned = 0m;
        for (int i = 0; i < _filledWindowCount; i++)
        {
            totalAbs += _absImbalances[i];
            totalSigned += _signedImbalances[i];
        }

        decimal windowVolume = _filledWindowCount * _bucketVolume;
        if (IsInitialized)
        {
            Value = DecimalMath.Clamp(totalAbs / windowVolume, 0m, 1m);
            SignedFlowImbalance = DecimalMath.Clamp(totalSigned / windowVolume, -1m, 1m);
        }

        int recentCount = Math.Min(_recentBuckets, _filledWindowCount);
        decimal recentSigned = 0m;
        for (int k = 1; k <= recentCount; k++)
        {
            int idx = (_writeIndex - k + _windowBuckets) % _windowBuckets;
            recentSigned += _signedImbalances[idx];
        }

        RecentSignedFlow = DecimalMath.Clamp(recentSigned / (recentCount * _bucketVolume), -1m, 1m);
    }
}
