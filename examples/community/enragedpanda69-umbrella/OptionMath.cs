namespace EnragedPanda69.Umbrella;

/// <summary>What an option is worth by Black and Scholes, on the coin's own price and without interest. Volatility is in points a year: 55 is 55%.</summary>
public static class OptionMath
{
    public static double PutPrice(double price, double strike, double years, double volatility)
    {
        double width = volatility / 100 * Math.Sqrt(years), d = (Math.Log(price / strike) / width) + (width / 2);
        return (strike * Normal(width - d)) - (price * Normal(-d));
    }

    /// <summary>The volatility that gives a put this price, found by halving a range sixty times. Nothing where no volatility gives it.</summary>
    public static double? Volatility(double price, double strike, double years, double premium)
    {
        double low = 0.5, high = 1000;
        if (premium <= PutPrice(price, strike, years, low) || premium >= PutPrice(price, strike, years, high))
        {
            return null;
        }

        for (int i = 0; i < 60; i++)
        {
            double middle = (low + high) / 2;
            (low, high) = PutPrice(price, strike, years, middle) < premium ? (middle, high) : (low, middle);
        }

        return (low + high) / 2;
    }

    /// <summary>The straight line nearest to weighted points: its height at zero and its slope.</summary>
    public static (double Level, double Slope) Line(IReadOnlyCollection<(double X, double Y, double Weight)> points)
    {
        double weight = points.Sum(p => p.Weight), x = points.Sum(p => p.Weight * p.X) / weight, y = points.Sum(p => p.Weight * p.Y) / weight;
        double slope = points.Sum(p => p.Weight * (p.X - x) * (p.Y - y)) / points.Sum(p => p.Weight * (p.X - x) * (p.X - x));
        return (y - (slope * x), slope);
    }

    /// <summary>The normal distribution, as its density times the series x + x^3/3 + x^5/(3*5) + ...</summary>
    public static double Normal(double x)
    {
        if (Math.Abs(x) > 8)
        {
            return x > 0 ? 1 : 0;
        }

        double term = x, sum = x;
        for (int n = 3; Math.Abs(term) > 1e-17; n += 2)
        {
            term *= x * x / n;
            sum += term;
        }

        return 0.5 + (sum * Math.Exp(-x * x / 2) / Math.Sqrt(2 * Math.PI));
    }
}
