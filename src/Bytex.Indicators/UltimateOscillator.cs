using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Ultimate Oscillator (Larry Williams): a multi-timeframe buying-pressure oscillator combining three weighted windows
/// (default 7, 14, and 28 bars with weights 4, 2, and 1) to reduce false divergences common in single-period oscillators.
///
/// <para>
/// It needs each bar's high, low, and close together with the prior bar's close to compute buying pressure and true
/// range, so a single value, quote, or trade cannot feed it.
/// </para>
/// </summary>
public sealed class UltimateOscillator : Indicator
{
    /// <summary>The conventional short window length.</summary>
    public const int DefaultShortPeriod = 7;

    /// <summary>The conventional medium window length.</summary>
    public const int DefaultMediumPeriod = 14;

    /// <summary>The conventional long window length.</summary>
    public const int DefaultLongPeriod = 28;

    private const decimal NeutralRatio = 0.5m;

    private readonly RollingWindow _bpShort;
    private readonly RollingWindow _trShort;
    private readonly RollingWindow _bpMedium;
    private readonly RollingWindow _trMedium;
    private readonly RollingWindow _bpLong;
    private readonly RollingWindow _trLong;
    private decimal _previousClose;
    private bool _hasPrevious;

    public UltimateOscillator(
        int shortPeriod = DefaultShortPeriod,
        int mediumPeriod = DefaultMediumPeriod,
        int longPeriod = DefaultLongPeriod)
        : base($"UO({shortPeriod},{mediumPeriod},{longPeriod})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(shortPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(mediumPeriod, shortPeriod);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(longPeriod, mediumPeriod);

        _bpShort = new RollingWindow(shortPeriod);
        _trShort = new RollingWindow(shortPeriod);
        _bpMedium = new RollingWindow(mediumPeriod);
        _trMedium = new RollingWindow(mediumPeriod);
        _bpLong = new RollingWindow(longPeriod);
        _trLong = new RollingWindow(longPeriod);
    }

    public int ShortPeriod => _bpShort.Capacity;

    public int MediumPeriod => _bpMedium.Capacity;

    public int LongPeriod => _bpLong.Capacity;

    /// <summary>Value from 0 to 100.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar)
    {
        decimal close = bar.Close.Value;
        HasInputs = true;

        if (!_hasPrevious)
        {
            _previousClose = close;
            _hasPrevious = true;
            return;
        }

        decimal trueLow = Math.Min(bar.Low.Value, _previousClose);
        decimal trueHigh = Math.Max(bar.High.Value, _previousClose);
        decimal buyingPressure = close - trueLow;
        decimal trueRange = trueHigh - trueLow;
        _previousClose = close;

        _bpShort.Add(buyingPressure);
        _trShort.Add(trueRange);
        _bpMedium.Add(buyingPressure);
        _trMedium.Add(trueRange);
        _bpLong.Add(buyingPressure);
        _trLong.Add(trueRange);

        if (!_bpLong.IsFull)
        {
            return;
        }

        // A flat window with zero true range has no directional pressure, so it reads as neutral (0.5 -> 50)
        // rather than dividing by zero.
        decimal avgShort = _trShort.Sum == 0m ? NeutralRatio : _bpShort.Sum / _trShort.Sum;
        decimal avgMedium = _trMedium.Sum == 0m ? NeutralRatio : _bpMedium.Sum / _trMedium.Sum;
        decimal avgLong = _trLong.Sum == 0m ? NeutralRatio : _bpLong.Sum / _trLong.Sum;

        Value = Scales.Percent * ((4m * avgShort) + (2m * avgMedium) + avgLong) / 7m;
        IsInitialized = true;
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("Ultimate Oscillator is built from high, low, and close, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) =>
        throw new NotSupportedException("Ultimate Oscillator needs bars.");

    public override void Update(TradeTick tick) =>
        throw new NotSupportedException("Ultimate Oscillator needs bars.");

    public override void Reset()
    {
        base.Reset();
        _bpShort.Clear();
        _trShort.Clear();
        _bpMedium.Clear();
        _trMedium.Clear();
        _bpLong.Clear();
        _trLong.Clear();
        _previousClose = 0m;
        _hasPrevious = false;
        Value = 0m;
    }
}
