namespace RebalancePremium;

/// <summary>
/// Goes on when equity is a set fraction below its peak and the market trend is down. Goes off when the trend is up
/// again, and the peak then starts from the equity of that day: a loss already taken must not put the brake back on at
/// the next small dip. It does not wait for the old peak, which half the exposure might never reach.
/// </summary>
public sealed class DrawdownBrake(decimal drawdown)
{
    public bool Engaged { get; private set; }

    public decimal Peak { get; private set; }

    public void Update(decimal equity, bool trendIsDown)
    {
        if (Engaged && !trendIsDown)
        {
            Engaged = false;
            Peak = equity;
        }

        Peak = Math.Max(Peak, equity);
        Engaged |= trendIsDown && equity <= Peak * (1m - drawdown);
    }
}
