using Bytex.Indicators;

namespace Slx202.Kalman;

/// <summary>All values here are from the prediction step, before the new close is assimilated.</summary>
internal readonly record struct Forecast(decimal Beta, decimal BetaError, decimal Z, decimal Energy, decimal Sol, decimal Eth);

/// <summary>Random walk in intercept and slope with one noisy relative-price observation.</summary>
internal sealed class HedgeFilter(Settings settings)
{
    private const decimal Ln2 = 0.6931471805599453094172321215m;
    private decimal _solAnchor;
    private decimal _ethAnchor;
    private decimal _alpha;
    private decimal _beta = 1m;
    private decimal _aa = settings.MeasurementNoise;
    private decimal _ab;
    private decimal _bb = 0.04m;
    private decimal _energy = 1m;

    public int Count { get; private set; }

    public Forecast? Observe(decimal sol, decimal eth)
    {
        if (Count++ == 0)
        {
            _solAnchor = sol;
            _ethAnchor = eth;
            return null;
        }

        decimal x = Log(eth / _ethAnchor);
        decimal y = Log(sol / _solAnchor);
        decimal innovation = y - _alpha - _beta * x;

        // H = [1, x]. P- = P + Q. The two components of P- H' also give the scalar forecast variance.
        decimal aa = _aa + settings.AlphaNoise;
        decimal ab = _ab;
        decimal bb = _bb + settings.BetaNoise;
        decimal u = aa + x * ab;
        decimal v = ab + x * bb;
        decimal r = settings.MeasurementNoise;
        decimal s = u + x * v + r;
        decimal z = innovation / DecimalMath.Sqrt(s);
        Forecast prediction = new(_beta, DecimalMath.Sqrt(bb), z, _energy, sol, eth);

        // Joseph update with A = I - K H. Store just the upper triangle.
        decimal ka = u / s;
        decimal kb = v / s;
        decimal a = 1m - ka;
        decimal b = -ka * x;
        decimal c = -kb;
        decimal d = 1m - kb * x;
        _aa = a * a * aa + 2m * a * b * ab + b * b * bb + ka * ka * r;
        _ab = a * c * aa + (a * d + b * c) * ab + b * d * bb + ka * kb * r;
        _bb = c * c * aa + 2m * c * d * ab + d * d * bb + kb * kb * r;
        _alpha += ka * innovation;
        _beta += kb * innovation;
        _energy += 0.06m * (z * z - _energy);
        return Count > settings.Warmup ? prediction : null;
    }

    // Range reduction keeps |t| <= 0.2. log(x) = 2 atanh((x-1)/(x+1)).
    private static decimal Log(decimal x)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(x);
        int exponent = 0;
        while (x > 1.5m)
        {
            x /= 2m;
            exponent++;
        }

        while (x < 0.75m)
        {
            x *= 2m;
            exponent--;
        }

        decimal t = (x - 1m) / (x + 1m);
        decimal sum = 0m;
        decimal power = t;
        for (int k = 1; k <= 41; k += 2)
        {
            sum += power / k;
            power *= t * t;
        }

        return exponent * Ln2 + 2m * sum;
    }
}
