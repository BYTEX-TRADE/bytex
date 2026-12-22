#:project FundingSqueeze.csproj
#:property PublishAot=false

using Astrorehan.FundingSqueeze;

foreach (int side in new[] { 1, -1 })
{
    decimal rate = -side * 0.0001m;
    var signal = Warm();
    // Each of the 18 true ranges spans two points, including this breakout.
    if (signal.Observe(101, 99, 100 + side, rate) != (side, 3m))
    {
        throw new InvalidOperationException("Expected a new breakout with three points of risk.");
    }

    if (signal.Observe(102, 98, 100 + 2 * side, rate) != null)
    {
        throw new InvalidOperationException("Consecutive records must not pyramid.");
    }

    if (Warm().Observe(101, 99, 100, rate) != null ||
        Warm().Observe(101, 99, 100 + side, -rate) != null ||
        Warm().Observe(101, 99, 100 + side, 0m) != null)
    {
        throw new InvalidOperationException("Ties, same-side funding and missing rates must not enter.");
    }

    // A gap from 100 to 106 (or 94) replaces a two-point range with six.
    decimal price = 100 + 6 * side;
    var gap = Warm().Observe(price, price, price, rate);
    if (gap?.Side != side || Math.Abs(gap.Value.Distance - 40m / 12m) > 0.00000000000000000001m)
    {
        throw new InvalidOperationException("True range must include the gap from the previous close.");
    }
}

static Squeeze Warm()
{
    Squeeze signal = new();
    for (int i = 0; i < 18; i++)
    {
        if (signal.Observe(101, 99, 100, -0.0001m) != null)
        {
            throw new InvalidOperationException("Signal before 18 complete ranges.");
        }
    }
    return signal;
}
