using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Relative strength index using Wilder's smoothing.
/// </summary>
public sealed class RelativeStrengthIndex : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    private readonly int _period;
    private decimal _avgGain;
    private decimal _avgLoss;
    private decimal _last;
    private int _count;

    public RelativeStrengthIndex(int period, PriceType priceType = PriceType.Last)
        : base($"RSI({period})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _period = period;
    }

    public int Period => _period;

    /// <summary>Value in the range 0–100.</summary>
    public decimal Value { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        if (!HasInputs)
        {
            _last = value;
            HasInputs = true;
            return;
        }

        decimal change = value - _last;
        _last = value;
        decimal gain = change > 0m ? change : 0m;
        decimal loss = change < 0m ? -change : 0m;
        _count++;

        if (_count <= _period)
        {
            // Store Wilder sums, avoiding the loss of sub-unit fractions on each seed input.
            _avgGain += gain;
            _avgLoss += loss;
        }
        else
        {
            _avgGain += gain - _avgGain / _period;
            _avgLoss += loss - _avgLoss / _period;
        }

        // Without a move both weights decay by the same factor. Re-dividing rounded tails introduces drift.
        if (change != 0m || _count == 1 || _period == 1)
        {
            Value = _avgLoss == 0m ? Scales.Percent : _avgGain / (_avgGain + _avgLoss) * Scales.Percent;
        }

        IsInitialized = _count >= _period;
    }

    public override void Reset()
    {
        base.Reset();
        _avgGain = 0m;
        _avgLoss = 0m;
        _last = 0m;
        _count = 0;
        Value = 0m;
    }
}

/// <summary>
/// Connors RSI: the average of a short RSI, an RSI of the up/down streak length, and the percent rank of the
/// one-bar rate of change. Three different questions - how far, how persistently, and how unusually - averaged
/// onto the same 0-100 scale, which is what makes it react faster than a plain RSI without a single component
/// being able to pin it alone.
/// </summary>
public sealed class ConnorsRsi : Indicator
{
    /// <summary>The periods this indicator is conventionally used with.</summary>
    public const int DefaultRsiPeriod = 3;

    /// <inheritdoc cref="DefaultRsiPeriod"/>
    public const int DefaultStreakPeriod = 2;

    /// <inheritdoc cref="DefaultRsiPeriod"/>
    public const int DefaultRankPeriod = 100;

    private readonly RelativeStrengthIndex _rsi;
    private readonly RelativeStrengthIndex _streakRsi;
    private readonly RollingWindow _rocWindow;
    private decimal _last;
    private int _streak;
    private bool _rankReady;

    public ConnorsRsi(
        int rsiPeriod = DefaultRsiPeriod,
        int streakPeriod = DefaultStreakPeriod,
        int rankPeriod = DefaultRankPeriod,
        PriceType priceType = PriceType.Last)
        : base($"CRSI({rsiPeriod},{streakPeriod},{rankPeriod})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rankPeriod, 1);
        _rsi = new RelativeStrengthIndex(rsiPeriod);
        _streakRsi = new RelativeStrengthIndex(streakPeriod);
        _rocWindow = new RollingWindow(rankPeriod);
    }

    /// <summary>Value in the range 0–100.</summary>
    public decimal Value { get; private set; }

    /// <summary>The plain RSI component.</summary>
    public decimal RsiValue => _rsi.Value;

    /// <summary>The RSI of the streak-length component.</summary>
    public decimal StreakRsiValue => _streakRsi.Value;

    /// <summary>Where the latest one-bar move ranks among the moves before it, 0–100.</summary>
    public decimal PercentRankValue { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        // The percent-rank component divides by the previous price, so a zero or negative price has no
        // meaningful rate of change. Refuse it before any state moves rather than ranking a nonsense move.
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, 0m);
        _rsi.UpdateRaw(value);
        if (!HasInputs)
        {
            _last = value;
            HasInputs = true;
            return;
        }

        decimal change = value - _last;
        _streak = change > 0m ? Math.Max(_streak, 0) + 1 : change < 0m ? Math.Min(_streak, 0) - 1 : 0;
        _streakRsi.UpdateRaw(_streak);

        if (_last != 0m)
        {
            decimal roc = change / _last * Scales.Percent;
            if (_rocWindow.Count > 0)
            {
                int below = 0;
                for (int i = 0; i < _rocWindow.Count; i++)
                {
                    if (_rocWindow[i] < roc)
                    {
                        below++;
                    }
                }

                PercentRankValue = below * Scales.Percent / _rocWindow.Count;
                _rankReady = _rocWindow.IsFull;
            }

            _rocWindow.Add(roc);
        }

        _last = value;
        Value = (_rsi.Value + _streakRsi.Value + PercentRankValue) / 3m;
        IsInitialized = _rsi.IsInitialized && _streakRsi.IsInitialized && _rankReady;
    }

    public override void Reset()
    {
        base.Reset();
        _rsi.Reset();
        _streakRsi.Reset();
        _rocWindow.Clear();
        _last = 0m;
        _streak = 0;
        _rankReady = false;
        Value = 0m;
        PercentRankValue = 0m;
    }
}

/// <summary>
/// Moving average convergence/divergence.
/// </summary>
public sealed class MovingAverageConvergenceDivergence : Indicator
{
    private readonly ExponentialMovingAverage _fast;
    private readonly ExponentialMovingAverage _slow;
    private readonly ExponentialMovingAverage _signal;

    /// <summary>The periods this indicator is conventionally used with.</summary>
    public const int DefaultFastPeriod = 12;

    /// <summary>The periods this indicator is conventionally used with.</summary>
    public const int DefaultSlowPeriod = 26;

    /// <summary>The periods this indicator is conventionally used with.</summary>
    public const int DefaultSignalPeriod = 9;

    public MovingAverageConvergenceDivergence(int fastPeriod = DefaultFastPeriod, int slowPeriod = DefaultSlowPeriod, int signalPeriod = DefaultSignalPeriod, PriceType priceType = PriceType.Last)
        : base($"MACD({fastPeriod},{slowPeriod},{signalPeriod})", priceType)
    {
        _fast = new ExponentialMovingAverage(fastPeriod);
        _slow = new ExponentialMovingAverage(slowPeriod);
        _signal = new ExponentialMovingAverage(signalPeriod);
    }

    public decimal Value { get; private set; }

    public decimal Signal { get; private set; }

    public decimal Histogram => Value - Signal;

    public override void UpdateRaw(decimal value)
    {
        _fast.UpdateRaw(value);
        _slow.UpdateRaw(value);
        Value = _fast.Value - _slow.Value;
        _signal.UpdateRaw(Value);
        Signal = _signal.Value;
        HasInputs = true;
        IsInitialized = _fast.IsInitialized && _slow.IsInitialized && _signal.IsInitialized;
    }

    public override void Reset()
    {
        base.Reset();
        _fast.Reset();
        _slow.Reset();
        _signal.Reset();
        Value = 0m;
        Signal = 0m;
    }
}

/// <summary>
/// Rate of change as a percentage over the period.
/// </summary>
public sealed class RateOfChange : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 10;

    private readonly RollingWindow _window;

    public RateOfChange(int period, PriceType priceType = PriceType.Last)
        : base($"ROC({period})", priceType)
    {
        // Over no bars a price is compared with itself, which reads as a rate of change of zero for ever.
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _window = new RollingWindow(period + 1);
    }

    public decimal Value { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        _window.Add(value);
        HasInputs = true;
        IsInitialized = _window.IsFull && _window.Oldest != 0m;
        Value = IsInitialized ? (value - _window.Oldest) / _window.Oldest * Scales.Percent : 0m;
    }

    public override void Reset()
    {
        base.Reset();
        _window.Clear();
        Value = 0m;
    }
}

/// <summary>
/// Stochastic oscillator (%K and %D).
/// </summary>
public sealed class Stochastics : Indicator
{
    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;
    private readonly SimpleMovingAverage _d;

    /// <summary>%K when the window is flat: the close is neither at a high nor at a low, so it reads as the middle.</summary>
    private const decimal NeutralValue = 50m;

    /// <summary>The periods this indicator is conventionally used with.</summary>
    public const int DefaultKPeriod = 14;

    /// <summary>The periods this indicator is conventionally used with.</summary>
    public const int DefaultDPeriod = 3;

    public Stochastics(int kPeriod = DefaultKPeriod, int dPeriod = DefaultDPeriod)
        : base($"STOCH({kPeriod},{dPeriod})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(kPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(dPeriod, 1);
        _highs = new RollingWindow(kPeriod);
        _lows = new RollingWindow(kPeriod);
        _d = new SimpleMovingAverage(dPeriod);
    }

    public decimal ValueK { get; private set; }

    public decimal ValueD { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        _highs.Add(high);
        _lows.Add(low);
        HasInputs = true;
        decimal highest = _highs.Max();
        decimal lowest = _lows.Min();
        decimal range = highest - lowest;
        ValueK = range == 0m ? NeutralValue : (close - lowest) / range * Scales.Percent;
        if (_highs.IsFull)
        {
            // %D averages %K, and a %K measured over a window that has not filled yet is not one of its inputs.
            _d.UpdateRaw(ValueK);
            ValueD = _d.Value;
        }

        IsInitialized = _d.IsInitialized;
    }

    public override void Reset()
    {
        base.Reset();
        _highs.Clear();
        _lows.Clear();
        _d.Reset();
        ValueK = 0m;
        ValueD = 0m;
    }
}

/// <summary>
/// On-balance volume.
/// </summary>
public sealed class OnBalanceVolume : Indicator
{
    private decimal _lastClose;

    public OnBalanceVolume()
        : base("OBV")
    {
    }

    public decimal Value { get; private set; }

    public override void Update(Bar bar)
    {
        if (HasInputs)
        {
            if (bar.Close.Value > _lastClose)
            {
                Value += bar.Volume.Value;
            }
            else if (bar.Close.Value < _lastClose)
            {
                Value -= bar.Volume.Value;
            }
        }

        _lastClose = bar.Close.Value;
        HasInputs = true;
        IsInitialized = true;
    }

    public override void Update(TradeTick tick)
    {
        if (HasInputs)
        {
            if (tick.Price.Value > _lastClose)
            {
                Value += tick.Size.Value;
            }
            else if (tick.Price.Value < _lastClose)
            {
                Value -= tick.Size.Value;
            }
        }

        _lastClose = tick.Price.Value;
        HasInputs = true;
        IsInitialized = true;
    }

    public override void UpdateRaw(decimal value)
    {
        _lastClose = value;
        HasInputs = true;
    }

    public override void Reset()
    {
        base.Reset();
        _lastClose = 0m;
        Value = 0m;
    }
}
