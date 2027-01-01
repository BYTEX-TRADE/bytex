#:project EthAsymmetry.csproj
#:property PublishAot=false

using Astrorehan.EthAsymmetry;

foreach (int side in new[] { -1, 1 })
{
    // The large move beats 41 small moves in squares (100 vs 41)
    // even though both net displacement and the count favor the other side.
    var mixed = new AsymmetryWindow();
    decimal price = 100;
    mixed.Observe(101, 99, price, 10);
    for (int i = 1; i <= 42; i++)
    {
        price += i == 1 ? 10 * side : -side;
        mixed.Observe(price + 1, price - 1, price, 10);
    }
    price += 2 * side;
    if (mixed.Observe(price + 1, price - 1, price, 11).Side != side)
    {
        throw new InvalidOperationException("The oldest change must still contribute its square.");
    }

    decimal prior = 100 + 42 * side;
    decimal close = prior + 2 * side;
    var early = Warm(side, changes: 41);
    decimal earlyClose = prior + side;
    if (early.Observe(earlyClose + 1, earlyClose - 1, earlyClose, 25).Side != 0)
    {
        throw new InvalidOperationException("A breakout after only 41 changes is too early.");
    }

    var window = Warm(side);
    if (window.Observe(close + 1, close - 1, close, 16) != (side, 37m / 18m))
    {
        throw new InvalidOperationException("Expected a fresh breakout with the gap in the true range.");
    }
    decimal next = close + 2 * side;
    if (window.Observe(next + 1, next - 1, next, 30).Side != 0)
    {
        throw new InvalidOperationException("A consecutive signal must not re-arm the entry.");
    }
    if (Warm(side).Observe(close + 1, close - 1, close, 15).Side != 0 ||
        Warm(side).Observe(close + 3, close - 1, close, 25).Side != 0 ||
        Warm(side).Observe(close + 1, close - 3, close, 25).Side != 0 ||
        Warm(side).Observe(prior + side + 1, prior + side - 1, prior + side, 25).Side != 0 ||
        Warm(side).Observe(prior + 1, prior - 1, prior, 25).Side != 0)
    {
        throw new InvalidOperationException("Median volume, quartile boundaries and touches must not qualify.");
    }
    // Fourteen repetitions of +1,+1,-1 (or the reverse) give a 2:1 tie.
    // Even a large trigger cannot push the prior week over the threshold.
    decimal jump = 100 + 24 * side;
    if (Warm(side, tie: true).Observe(jump + 1, jump - 1, jump, 30).Side != 0)
    {
        throw new InvalidOperationException("The squared moves must strictly exceed a two-to-one ratio.");
    }
}

static AsymmetryWindow Warm(int side, bool tie = false, int changes = 42)
{
    var window = new AsymmetryWindow();
    decimal close = 100;
    window.Observe(101, 99, close, 100);
    for (int i = 1; i <= changes; i++)
    {
        close += tie && i % 3 == 0 ? -side : side;
        if (window.Observe(close + 1, close - 1, close, i <= 21 ? 10 : 20).Side != 0)
        {
            throw new InvalidOperationException("Need 42 prior changes before a signal.");
        }
    }
    return window;
}
