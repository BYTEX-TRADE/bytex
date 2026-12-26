using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>
/// Stochastic RSI: the stochastic oscillator applied to RSI values instead of price.
/// Raw = (RSI - lowest RSI over the stochastic period) / (highest - lowest) * 100.
/// K is a simple moving average of Raw; D is a simple moving average of K.
/// A flat RSI window (highest == lowest) reports Raw 0, documented here because
/// references differ on the 0/0 case.
/// </summary>
public sealed class StochasticRelativeStrengthIndex : Indicator
{
    public const int DefaultRsiPeriod = 14;
    public const int DefaultStochasticPeriod = 14;
    public const int DefaultSmoothK = 3;
    public const int DefaultSmoothD = 3;

    private readonly RelativeStrengthIndex _rsi;
    private readonly Queue<decimal> _rsiWindow = new();
    private readonly Queue<decimal> _rawWindow = new();
    private readonly Queue<decimal> _kWindow = new();
    private readonly int _stochasticPeriod;
    private readonly int _smoothK;
    private readonly int _smoothD;

    public StochasticRelativeStrengthIndex(
        int rsiPeriod = DefaultRsiPeriod,
        int stochasticPeriod = DefaultStochasticPeriod,
        int smoothK = DefaultSmoothK,
        int smoothD = DefaultSmoothD,
        PriceType priceType = PriceType.Last)
        : base($"STOCHRSI({rsiPeriod},{stochasticPeriod},{smoothK},{smoothD})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(stochasticPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(smoothK, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(smoothD, 1);
        _rsi = new RelativeStrengthIndex(rsiPeriod, priceType);
        _stochasticPeriod = stochasticPeriod;
        _smoothK = smoothK;
        _smoothD = smoothD;
    }

    /// <summary>Unsmoothed stochastic-of-RSI, 0-100.</summary>
    public decimal Raw { get; private set; }

    /// <summary>Smoothed %K, 0-100.</summary>
    public decimal K { get; private set; }

    /// <summary>Signal %D, 0-100.</summary>
    public decimal D { get; private set; }

    /// <summary>Primary value (%K), matching the Value convention of RSI.</summary>
    public decimal Value => K;

    public override void UpdateRaw(decimal value)
    {
        _rsi.UpdateRaw(value);
        HasInputs = true;
        if (!_rsi.IsInitialized)
        {
            return;
        }

        _rsiWindow.Enqueue(_rsi.Value);
        if (_rsiWindow.Count > _stochasticPeriod)
        {
            _rsiWindow.Dequeue();
        }

        if (_rsiWindow.Count < _stochasticPeriod)
        {
            return;
        }

        decimal lo = _rsiWindow.Min();
        decimal hi = _rsiWindow.Max();
        Raw = hi == lo ? 0m : (_rsi.Value - lo) / (hi - lo) * 100m;

        _rawWindow.Enqueue(Raw);
        if (_rawWindow.Count > _smoothK)
        {
            _rawWindow.Dequeue();
        }

        if (_rawWindow.Count < _smoothK)
        {
            return;
        }

        K = _rawWindow.Average();
        _kWindow.Enqueue(K);
        if (_kWindow.Count > _smoothD)
        {
            _kWindow.Dequeue();
        }

        if (_kWindow.Count < _smoothD)
        {
            return;
        }

        D = _kWindow.Average();
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _rsi.Reset();
        _rsiWindow.Clear();
        _rawWindow.Clear();
        _kWindow.Clear();
        Raw = 0m;
        K = 0m;
        D = 0m;
    }
}
