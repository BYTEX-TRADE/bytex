namespace Sireadell.PaidToWait.Tool;

/// <summary>What a series returned, and the most it fell from an earlier best, both in percent.</summary>
public sealed record Performance(decimal ReturnPercent, decimal DrawdownPercent)
{
    public static Performance Of(decimal start, IEnumerable<decimal> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        decimal best = start;
        decimal last = start;
        decimal worst = 0m;
        foreach (decimal value in values)
        {
            best = Math.Max(best, value);
            worst = Math.Max(worst, (best - value) / best);
            last = value;
        }

        return new Performance(100m * ((last / start) - 1m), 100m * worst);
    }

    public override string ToString() => FormattableString.Invariant($"return {ReturnPercent,8:0.00} %, maximum drawdown {DrawdownPercent,6:0.00} %");
}
