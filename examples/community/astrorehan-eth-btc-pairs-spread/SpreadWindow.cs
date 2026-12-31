using Bytex.Indicators;

namespace Astrorehan.EthBtcPairsSpread;

internal sealed class SpreadWindow(int lookback)
{
    private readonly RollingWindow _spreads = new(lookback);
    private readonly RollingWindow _ethReturns = new(lookback);
    private readonly RollingWindow _btcReturns = new(lookback);
    private decimal _lastEth;
    private decimal _lastBtc;

    public (decimal Z, decimal Correlation)? Update(decimal ethClose, decimal btcClose)
    {
        decimal eth = Log(ethClose);
        decimal btc = Log(btcClose);
        if (_spreads.Count > 0)
        {
            _ethReturns.Add(eth - _lastEth);
            _btcReturns.Add(btc - _lastBtc);
        }

        _lastEth = eth;
        _lastBtc = btc;
        decimal spread = eth - btc;
        (decimal Z, decimal Correlation)? signal = null;
        if (_spreads.IsFull)
        {
            // Score the new observation against the previous window before it moves the mean.
            decimal sigma = _spreads.StandardDeviation();
            signal = sigma == 0m ? (0m, 0m) : ((spread - _spreads.Average) / sigma, Correlation());
        }

        _spreads.Add(spread);
        return signal;
    }

    private decimal Correlation()
    {
        decimal xy = 0m, xx = 0m, yy = 0m;
        for (int i = 0; i < _ethReturns.Count; i++)
        {
            decimal x = _ethReturns[i] - _ethReturns.Average;
            decimal y = _btcReturns[i] - _btcReturns.Average;
            xy += x * y;
            xx += x * x;
            yy += y * y;
        }

        decimal scale = DecimalMath.Sqrt(xx * yy);
        return scale == 0m ? 0m : xy / scale;
    }

    // Reduce to [1, 2) so log(x) = 2 * atanh((x - 1) / (x + 1)) converges with |t| <= 1/3.
    private static decimal Log(decimal x)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(x);
        const decimal Ln2 = 0.6931471805599453094172321215m;
        int exponent = 0;
        while (x >= 2m)
        {
            x /= 2m;
            exponent++;
        }

        while (x < 1m)
        {
            x *= 2m;
            exponent--;
        }

        decimal t = (x - 1m) / (x + 1m);
        decimal sum = 0m;
        decimal term = t;
        for (int k = 1; term != 0m; k += 2)
        {
            sum += term / k;
            term *= t * t;
        }

        return exponent * Ln2 + 2m * sum;
    }
}
