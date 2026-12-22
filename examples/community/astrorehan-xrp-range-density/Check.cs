#:project XrpRangeDensity.csproj
#:property PublishAot=false

using Astrorehan.XrpRangeDensity;

foreach (int side in new[] { -1, 1 })
{
    decimal close = 100 + side;
    decimal high = close + 1;
    decimal low = close - 1;

    // Last close was 100 - side. The gap raises the trigger's true range
    // from two to three, so its density is 16/3. Nine prior values are 5.
    if (Warm(side).Observe(high, low, close, 16) != (side, 37m / 18m))
    {
        throw new InvalidOperationException("Expected a reversal and a gap-adjusted sizing distance.");
    }
    if (Warm(side, wins: 8).Observe(high, low, close, 16).Side != 0 ||
        Warm(side).Observe(high, low, close, 15).Side != 0)
    {
        throw new InvalidOperationException("Eight wins or ties at the threshold cannot qualify.");
    }

    if (Warm(side).Observe(close, close, close, 100).Side != 0 ||
        Warm(side).Observe(102, 98, 100, 100).Side != 0)
    {
        throw new InvalidOperationException("Range equal to the median or a touch of the extreme must fail.");
    }
    if (Warm(side, changes: 17).Observe(high, low, close, 100).Side != 0 ||
        Warm(-side).Observe(104, 96, 100 + 3 * side, 100).Side != 0 ||
        Warm(0).Observe(104, 96, 100 + 3 * side, 100).Side != 0)
    {
        throw new InvalidOperationException("Require full warm-up and a prior move against the breakout.");
    }
}

static DensityWindow Warm(int side, int wins = 9, int changes = 18)
{
    DensityWindow window = new();
    window.Observe(101, 99, 100, 20);
    for (int i = 1; i <= changes; i++)
    {
        decimal price = i == changes ? 100 - side : 100;
        // Put the low-density observations first so including the trigger
        // in its own comparison would evict a required vote.
        int offset = i - (changes - 12) - 1;
        decimal volume = offset >= 0 && offset < wins ? 10 : 20;
        if (window.Observe(price + 1, price - 1, price, volume).Side != 0)
        {
            throw new InvalidOperationException("Unexpected warm-up signal.");
        }
    }
    return window;
}
