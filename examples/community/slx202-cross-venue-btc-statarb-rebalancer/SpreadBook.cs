using Bytex.Indicators;

namespace Slx202.BtcArb;

/// <summary>Spread units are basis points. Local absolute returns remain fractions of price.</summary>
internal sealed class SpreadBook(Settings settings)
{
    private const int Warmup = 72;
    private readonly decimal[] _previous = new decimal[2];
    private readonly decimal[] _movement = new decimal[2];
    private decimal _center;
    private decimal _variance;
    private int _count;
    private int _tilt;
    private int _age;

    public bool Ready => _count >= Warmup;

    public int Signal(decimal spread, decimal feeDifference)
    {
        if (!Ready || !settings.UseSpread)
        {
            return 0;
        }

        decimal residual = spread - _center;
        decimal sigma = Math.Max(0.5m, DecimalMath.Sqrt(_variance));
        decimal z = residual / sigma;

        // Positive means Binance rich. A small remaining premium is insufficient to keep the tilt.
        if (Math.Abs(z) >= settings.EntryZ && Math.Abs(residual) > feeDifference)
        {
            _tilt = Math.Sign(z) * (Math.Abs(z) >= 2m * settings.EntryZ ? 2 : 1);
            _age = 0;
        }
        else if (Math.Sign(_tilt) * z <= settings.ReleaseZ || ++_age >= 3)
        {
            _tilt = 0;
        }

        return _tilt;
    }

    public decimal Offset(int venue, decimal maker, decimal skew, bool buy)
    {
        // Asking below target and bidding above target both require a larger concession.
        decimal width = Math.Max(2m * maker + 0.0002m, maker + 0.4m * _movement[venue]);
        decimal adjustment = (buy ? 1m : -1m) * Math.Clamp(skew, -1m, 1m);
        return Math.Max(maker, width * (1m + 0.5m * adjustment));
    }

    public void Observe(decimal spread, decimal[] closes)
    {
        decimal rate = settings.Rate;
        if (_count == 0)
        {
            _center = spread;
        }
        else
        {
            decimal error = spread - _center;
            _center += rate * error;
            _variance = (1m - rate) * (_variance + rate * error * error);
            for (int i = 0; i < 2; i++)
            {
                decimal move = Math.Abs(closes[i] / _previous[i] - 1m);
                _movement[i] += rate * (move - _movement[i]);
            }
        }

        closes.CopyTo(_previous, 0);
        _count++;
    }
}
