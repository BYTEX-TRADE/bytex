using System.Globalization;

namespace Ryugi62.ClaimOnTrial;

/// <summary>
/// Tests the claim "a trade makes at least <c>claim</c> times its risk on average, after costs" against the trades
/// as they close, one at a time.
/// </summary>
/// <remarks>
/// <para>
/// Evidence starts at 1. A trade that returned r times its risk multiplies it by 1 - stake * (r - claim): a bet, at
/// fair odds if the claim is exactly true, that the trade falls short of it. While the claim holds, evidence is a
/// nonnegative supermartingale, so by Ville's inequality the chance that it EVER reaches 1 / falseStop is at most
/// falseStop. That is what allows it to be looked at after every trade without spending the error rate.
/// </para>
/// <para>
/// The bound asks for one thing of the trades: no return may be so large that the factor goes negative. The largest
/// return allowed is <see cref="LargestReturn"/>. The take-profit order keeps a trade far under it. A larger one is
/// counted as that much, which leaves the evidence at zero and the strategy trading.
/// Everything is decimal, and there is no logarithm, so a run gives the same evidence on every machine.
/// </para>
/// </remarks>
public sealed class ClaimTest
{
    private readonly decimal _claim;
    private readonly decimal _stake;
    private readonly decimal _limit;

    public ClaimTest(decimal claim, decimal stake, decimal falseStop)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stake);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(falseStop);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(falseStop, 1m);
        _claim = claim;
        _stake = stake;
        _limit = 1m / falseStop;
    }

    public decimal Evidence { get; private set; } = 1m;

    public int Trades { get; private set; }

    /// <summary>True from the first trade that brought the evidence to the limit, and for good.</summary>
    public bool Refuted { get; private set; }

    public decimal LargestReturn => _claim + (1m / _stake);

    /// <summary>Counts one closed trade. Nothing is counted once the claim is refuted.</summary>
    public void Add(decimal returnOnRisk)
    {
        if (Refuted)
        {
            return;
        }

        Trades++;
        Evidence *= 1m - (_stake * (Math.Min(returnOnRisk, LargestReturn) - _claim));
        Refuted = Evidence >= _limit;
    }

    public string Save() => string.Create(CultureInfo.InvariantCulture, $"{Evidence}|{Trades}|{(Refuted ? 1 : 0)}");

    public void Load(string saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        string[] parts = saved.Split('|');
        Evidence = decimal.Parse(parts[0], CultureInfo.InvariantCulture);
        Trades = int.Parse(parts[1], CultureInfo.InvariantCulture);
        Refuted = parts[2] == "1";
    }
}
