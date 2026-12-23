using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Ultimate Oscillator (Williams): buying pressure over three horizons,
/// weighted 4:2:1 toward the shortest, so a single timeframe cannot fake a
/// divergence on its own.
///
///   BP = close - min(low, previous close)
///   TR = max(high, previous close) - min(low, previous close)
///   avg(n) = sum of BP over n bars / sum of TR over n bars
///   UO = 100 * (4 * avg(short) + 2 * avg(medium) + avg(long)) / 7
///
/// Conventionally 7, 14 and 28 bars. Seeding: the first bar only supplies the
/// previous close, so BP/TR samples start on bar 2 and <see cref="Value"/>
/// stays 0 with <see cref="Indicator.IsInitialized"/> false until the long
/// window fills - bar <see cref="LongPeriod"/> + 1 (29 by default). A window
/// whose total true range is zero (price never moved) has no buying pressure
/// to share out; it contributes the neutral 0.5 rather than 0, so a flat
/// market reads 50, the midpoint, instead of maximally oversold.
/// </summary>
public sealed class UltimateOscillator : Indicator
{
    public const int DefaultShortPeriod = 7;
    public const int DefaultMediumPeriod = 14;
    public const int DefaultLongPeriod = 28;

    private readonly RollingWindow _shortPressure;
    private readonly RollingWindow _shortRange;
    private readonly RollingWindow _mediumPressure;
    private readonly RollingWindow _mediumRange;
    private readonly RollingWindow _longPressure;
    private readonly RollingWindow _longRange;
    private decimal _previousClose;
    private bool _hasPrevious;

    public UltimateOscillator(
        int shortPeriod = DefaultShortPeriod,
        int mediumPeriod = DefaultMediumPeriod,
        int longPeriod = DefaultLongPeriod)
        : base($"ULTOSC({shortPeriod},{mediumPeriod},{longPeriod})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(shortPeriod, 1);
        // The 4:2:1 weighting only means "shortest counts most" while the
        // horizons are actually ordered; refuse anything else up front.
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(mediumPeriod, shortPeriod);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(longPeriod, mediumPeriod);
        _shortPressure = new RollingWindow(shortPeriod);
        _shortRange = new RollingWindow(shortPeriod);
        _mediumPressure = new RollingWindow(mediumPeriod);
        _mediumRange = new RollingWindow(mediumPeriod);
        _longPressure = new RollingWindow(longPeriod);
        _longRange = new RollingWindow(longPeriod);
    }

    public int ShortPeriod => _shortPressure.Capacity;

    public int MediumPeriod => _mediumPressure.Capacity;

    public int LongPeriod => _longPressure.Capacity;

    /// <summary>Value from 0 to 100.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar) => Add(bar.High.Value, bar.Low.Value, bar.Close.Value);

    /// <summary>
    /// Feeds a single value as a flat bar (high = low = close), for a caller
    /// with no bars: buying pressure is then the up-move and true range the
    /// absolute move, which is all a single price can say.
    /// </summary>
    public override void UpdateRaw(decimal value) => Add(value, value, value);

    public override void Reset()
    {
        base.Reset();
        _shortPressure.Clear();
        _shortRange.Clear();
        _mediumPressure.Clear();
        _mediumRange.Clear();
        _longPressure.Clear();
        _longRange.Clear();
        _previousClose = 0m;
        _hasPrevious = false;
        Value = 0m;
    }

    private void Add(decimal high, decimal low, decimal close)
    {
        HasInputs = true;
        if (!_hasPrevious)
        {
            _previousClose = close;
            _hasPrevious = true;
            return;
        }

        decimal floor = Math.Min(low, _previousClose);
        decimal pressure = close - floor;
        decimal range = Math.Max(high, _previousClose) - floor;
        _previousClose = close;

        _shortPressure.Add(pressure);
        _shortRange.Add(range);
        _mediumPressure.Add(pressure);
        _mediumRange.Add(range);
        _longPressure.Add(pressure);
        _longRange.Add(range);

        if (!_longPressure.IsFull)
        {
            return;
        }

        decimal weighted = 4m * Average(_shortPressure, _shortRange)
            + 2m * Average(_mediumPressure, _mediumRange)
            + Average(_longPressure, _longRange);
        Value = 100m * weighted / 7m;
        IsInitialized = true;
    }

    private static decimal Average(RollingWindow pressure, RollingWindow range) =>
        range.Sum == 0m ? 0.5m : pressure.Sum / range.Sum;
}
