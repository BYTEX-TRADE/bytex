#:project BtcImpulse.csproj
#:property PublishAot=false

using Astrorehan.BtcImpulse;

foreach (int side in new[] { 1, -1 })
{
    // The previous close is 100. A range of four exactly doubles the
    // normal range. The close lies on the inclusive outer-quartile edge.
    Snapshot edge = side > 0 ? new(104, 100, 103, 51) : new(100, 96, 97, 49);
    var window = Warm(side);
    if (window.Update(edge) != (side, 38m / 18m))
    {
        throw new InvalidOperationException("Expected a confirmed crossing at both thresholds.");
    }

    Snapshot repeated = side > 0 ? new(109, 103, 109, 52) : new(97, 91, 91, 48);
    if (window.Update(repeated).Side != 0)
    {
        throw new InvalidOperationException("A second impulse on the same side cannot reopen.");
    }

    if (Warm(side).Update(edge with { Confirmation = 50 }).Side != 0
        || Warm(side).Update(edge with { Confirmation = 50 - side }).Side != 0
        || Warm(-side).Update(edge).Side != 0
        || Warm(side).Update(edge with { Close = edge.Close - 0.01m * side }).Side != 0)
    {
        throw new InvalidOperationException("Missing confirmation, a reversal or a central close should veto the entry.");
    }
}

// The wick breaks the old high, but a close exactly on it is insufficient.
if (Warm(1).Update(new Snapshot(102, 98, 101, 51)).Side != 0
    || Warm(1).Update(new Snapshot(103.99m, 100, 103.99m, 51)).Side != 0)
{
    throw new InvalidOperationException("Expected a strict crossing with sufficient true range.");
}

static ImpulseWindow Warm(int direction)
{
    var window = new ImpulseWindow();
    for (int i = 0; i < 43; i++)
    {
        decimal close = i == 42 ? 100 : 100 - direction;
        if (window.Update(new Snapshot(close + 1, close - 1, close, 50)).Side != 0)
        {
            throw new InvalidOperationException("Entered without a full prior week.");
        }
    }
    return window;
}
