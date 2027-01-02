namespace Sireadell.ClosedOnSunday.Tool;

/// <summary>
/// One week in one market: what was paid for a coin, and what a coin cost at each of the two moments. A gain is in basis
/// points of the coins received, which is the same as cents for each 100 dollars spent. The fee is the same share of the
/// money every time and falls out.
/// </summary>
public sealed record Purchase(string Market, long Friday, bool First, decimal Paid, decimal Sunday, decimal Monday, decimal? FridayClose, decimal? SundayClose, decimal Spent, decimal Amount)
{
    /// <summary>Against half the money on Sunday and half on Monday.</summary>
    public decimal AgainstSplit => 10_000m * ((1m / Paid / (((1m / Sunday) + (1m / Monday)) / 2m)) - 1m);

    public decimal AgainstSunday => 10_000m * ((Sunday / Paid) - 1m);

    public decimal AgainstMonday => 10_000m * ((Monday / Paid) - 1m);

    /// <summary>The weekend's move that the rule saw. Null when one of the two prices was missing.</summary>
    public decimal? Move => FridayClose is { } a && SundayClose is { } b ? 10_000m * ((b / a) - 1m) : null;

    public int Year => Markets.Time(Friday).Year;

    /// <summary>
    /// The purchases of one arm beside the two fixed days. <paramref name="sunday"/> and <paramref name="monday"/> give the
    /// fixed days from the Engine. Without them they come from the replay.
    /// </summary>
    public static List<Purchase> Of(Arm arm, IReadOnlyDictionary<string, Tape> tapes, Arm? sunday = null, Arm? monday = null)
    {
        ArgumentNullException.ThrowIfNull(arm);
        ArgumentNullException.ThrowIfNull(tapes);
        List<Purchase> all = [];
        for (int i = 0; i < arm.Markets.Length; i++)
        {
            string market = arm.Markets[i];
            Tape tape = tapes[market];
            decimal amount = arm.Amounts[i];
            Dictionary<long, List<Fill>> own = Weeks(arm, market);
            Dictionary<long, List<Fill>>? first = sunday is null ? null : Weeks(sunday, market);
            Dictionary<long, List<Fill>>? second = monday is null ? null : Weeks(monday, market);
            List<Fill> Fixed(Dictionary<long, List<Fill>>? weeks, long friday, bool isFirst) =>
                weeks is null ? Replay.Week(tape, friday, isFirst, amount, arm.MinShare, arm.Hours) : weeks.GetValueOrDefault(friday, []);
            foreach (long friday in Replay.Fridays(tape, arm.Shift, arm.Hours))
            {
                List<Fill> fills = own.GetValueOrDefault(friday, []);
                if (Replay.Price(fills) is { } paid && Replay.Price(Fixed(first, friday, true)) is { } early && Replay.Price(Fixed(second, friday, false)) is { } late)
                {
                    long now = friday + arm.Hours.First;
                    all.Add(new Purchase(market, friday, fills[0].Sent < friday + arm.Hours.Second, paid, early, late, tape.Close(friday, now), tape.Close(friday + arm.Hours.Look, now), fills.Sum(f => f.Price * f.Coins), amount));
                }
            }
        }

        return all;
    }

    /// <summary>An arm's fills in one market by the Friday before the order was sent.</summary>
    public static Dictionary<long, List<Fill>> Weeks(Arm arm, string market)
    {
        ArgumentNullException.ThrowIfNull(arm);
        return arm.Orders.Where(o => o.Market == market)
            .Select(o => new Fill(o.Sent / Markets.Hour, o.End, o.Price, o.Coins))
            .GroupBy(f => FridayBefore(f.Sent, arm.Shift))
            .ToDictionary(g => g.Key, g => g.OrderBy(f => f.End).ToList());
    }

    private static long FridayBefore(long hour, int shiftDays)
    {
        DateTime time = Markets.Time(hour).AddDays(-shiftDays);
        DateTime friday = time.Date.AddDays(-(((int)time.DayOfWeek - (int)DayOfWeek.Friday + 7) % 7)).AddHours(21);
        return Markets.Of((friday > time ? friday.AddDays(-7) : friday).AddDays(shiftDays));
    }
}

/// <summary>
/// The mean of weekly means. Purchases of one weekend in several markets share its news, so a week counts once, and t is
/// worked out from the weeks.
/// </summary>
public readonly record struct Stat(double Mean, double T, int Weeks, int Purchases, double Better)
{
    public static Stat Of(IEnumerable<Purchase> purchases, Func<Purchase, decimal> gain)
    {
        Purchase[] all = [.. purchases];
        double[] weeks = [.. all.GroupBy(p => p.Friday).Select(g => g.Average(p => (double)gain(p)))];
        return new Stat(weeks.Length == 0 ? 0.0 : weeks.Average(), TOf(weeks), weeks.Length, all.Length, all.Length == 0 ? 0.0 : 100.0 * all.Count(p => gain(p) > 0m) / all.Length);
    }

    public static double TOf(IReadOnlyCollection<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count < 2)
        {
            return 0.0;
        }

        double mean = values.Average();
        double deviation = Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1));
        return deviation == 0.0 ? 0.0 : mean / deviation * Math.Sqrt(values.Count);
    }

    public override string ToString() => FormattableString.Invariant($"{Mean,6:0.0}  t {T,5:0.0}  weeks {Weeks,3}  purchases {Purchases,4}  better {Better,3:0} %");
}
