namespace Bytex.Community.KamaVolatilityRegime;

/// <summary>
/// Perry Kaufman's adaptive moving average (KAMA), computed in <see cref="decimal"/> only.
///
/// <para>
/// Over the last <c>period</c> closes the efficiency ratio is the net change divided by the
/// distance actually travelled: ER = |C[t] - C[t-n]| / sum(|C[i] - C[i-1]|). The smoothing
/// constant is SC = (ER * (2/(fast+1) - 2/(slow+1)) + 2/(slow+1))^2, and
/// KAMA[t] = KAMA[t-1] + SC * (C[t] - KAMA[t-1]). The first value is produced on close number
/// <c>period + 1</c> and is seeded from the previous close.
/// </para>
/// </summary>
public sealed class KaufmanAverage
{
    private readonly int _period;
    private readonly decimal _fastSc;
    private readonly decimal _slowSc;
    private readonly decimal[] _closes;
    private int _count;
    private int _head;

    public KaufmanAverage(int period, int fastPeriod = 2, int slowPeriod = 30)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(fastPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(slowPeriod, fastPeriod);
        _period = period;
        _fastSc = 2m / (fastPeriod + 1m);
        _slowSc = 2m / (slowPeriod + 1m);
        _closes = new decimal[period + 1];
    }

    public int Period => _period;

    /// <summary>Number of closes received.</summary>
    public int Count => _count;

    /// <summary>True once the first KAMA value exists.</summary>
    public bool IsInitialized { get; private set; }

    public decimal Value { get; private set; }

    /// <summary>Efficiency ratio of the latest update, 0 (pure noise) to 1 (straight line).</summary>
    public decimal EfficiencyRatio { get; private set; }

    public void Update(decimal close)
    {
        int len = _closes.Length;
        if (_count < len)
        {
            _closes[_count] = close;
        }
        else
        {
            _closes[_head] = close;
            _head = (_head + 1) % len;
        }

        _count++;
        if (_count < len)
        {
            return;
        }

        // _closes[_head] is C[t-n]; the slot before the newest is C[t-1].
        decimal oldest = _closes[_head];
        int newest = (_head + len - 1) % len;
        decimal previousClose = _closes[(newest + len - 1) % len];

        decimal change = Math.Abs(close - oldest);
        decimal volatility = 0m;
        for (int i = 0; i < _period; i++)
        {
            decimal a = _closes[(_head + i) % len];
            decimal b = _closes[(_head + i + 1) % len];
            volatility += Math.Abs(b - a);
        }

        decimal er = volatility == 0m ? 0m : change / volatility;
        decimal scBase = er * (_fastSc - _slowSc) + _slowSc;
        decimal sc = scBase * scBase;
        decimal prior = IsInitialized ? Value : previousClose;
        Value = prior + sc * (close - prior);
        EfficiencyRatio = er;
        IsInitialized = true;
    }
}

/// <summary>Wilder's average true range.</summary>
public sealed class WilderAtr
{
    private readonly int _period;
    private readonly List<decimal> _seed = [];
    private decimal? _previousClose;

    public WilderAtr(int period)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _period = period;
    }

    public bool IsInitialized { get; private set; }

    public decimal Value { get; private set; }

    public void Update(decimal high, decimal low, decimal close)
    {
        decimal tr = _previousClose is decimal prev
            ? Math.Max(high - low, Math.Max(Math.Abs(high - prev), Math.Abs(low - prev)))
            : high - low;
        _previousClose = close;

        if (!IsInitialized)
        {
            _seed.Add(tr);
            if (_seed.Count == _period)
            {
                Value = _seed.Sum() / _period;
                IsInitialized = true;
                _seed.Clear();
            }

            return;
        }

        Value = (Value * (_period - 1) + tr) / _period;
    }
}
