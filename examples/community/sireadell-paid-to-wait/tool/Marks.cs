using System.Globalization;

namespace Sireadell.PaidToWait.Tool;

/// <summary>How much more one coin's account ended with than the same rule waiting in USDT.</summary>
/// <param name="Coin">The coin.</param>
/// <param name="Percent">Difference of the logarithms of the two final values, in percent.</param>
/// <param name="Fees">The part of it that comes from paying less in fees.</param>
/// <param name="Tickets">What the futures earned, their fees taken off: spot value after against before, added up.</param>
/// <param name="IdleFees">What the other account paid for selling and buying the coin.</param>
/// <param name="Fall">The most this difference ever fell from its best, at a midnight.</param>
/// <param name="Interest">What USDT at 4 % a year would have added to the other account, in percent. Arithmetic, not a run.</param>
/// <param name="Years">Years spent waiting.</param>
internal sealed record Gap(string Coin, decimal Percent, decimal Fees, decimal Tickets, decimal IdleFees, decimal Fall, decimal Interest, decimal Years)
{
    private const double Rate = 0.04;

    /// <summary>What is left: orders that filled later or in parts, small remainders, and prices that moved meanwhile. Luck, either way.</summary>
    public decimal Rest => Percent - Tickets - IdleFees;

    public static Gap Of(string coin, Replay run, Replay idle, long until = long.MaxValue)
    {
        Dictionary<long, Point> other = idle.Points[coin].ToDictionary(p => p.At);
        double best = 0, last = 0, fall = 0;
        long hours = 0, end = 0;

        // Both begin with the same coins, up to the smallest step of a spot order.
        double start = Math.Log((double)(idle.StartCoins[coin] / run.StartCoins[coin]));
        foreach (Point p in run.Points[coin])
        {
            if (p.At > until || !other.TryGetValue(p.At, out Point? q))
            {
                continue;
            }

            end = p.At;
            hours += q.Out ? 1 : 0;
            last = start + Math.Log((double)(p.Dollars / q.Dollars));
            if (p.At % Markets.Day == 0)
            {
                best = Math.Max(best, last);
                fall = Math.Max(fall, best - last);
            }
        }

        double years = hours / 8766.0;
        decimal idleFees = 100m * idle.FeeShare(coin, end);
        double earned = run.Tickets.Where(t => t.Coin == coin && t.SoldAt < end && t.ClosedAt < end).Sum(t => Math.Log((double)(t.Delivered / (t.CoinsBefore * t.SpotBefore))));
        return new Gap(coin, Percent100(last), idleFees - (100m * run.FeeShare(coin, end)), Percent100(earned), idleFees, Percent100(fall), Percent100(years * Math.Log(1 + Rate)), (decimal)years);
    }

    private static decimal Percent100(double value) => 100m * (decimal)value;
}

/// <summary><c>marks</c> judges the six pass marks from six saved runs, and <c>gap</c> compares any run with its USDT twin.</summary>
internal static class Marks
{
    public static int Gap(Dictionary<string, string> options)
    {
        Compare(options, "run", "idle", Program.Decimal(options, "extra", "0"));
        return 0;
    }

    public static int Run(Dictionary<string, string> options)
    {
        const decimal dearer = 0.0004m;
        (Replay run, Gap[] main) = Compare(options, "run", "idle", 0m);
        (_, Gap[] dear) = Compare(options, "dear", "dear-idle", dearer);
        (_, Gap[] late) = Compare(options, "late", "late-idle", 0m);
        Ticket[] rolled = [.. run.Tickets.Where(t => t.Rolled)];
        Point[] sold = [.. run.Points.Values.SelectMany(p => p).Where(p => p.Sold > 0m)];
        Point[] whole = [.. sold.Where(p => p.Whole)];
        decimal drift = whole.Length == 0 ? 0m : 100m * whole.Max(p => Math.Abs(p.Drift));
        decimal filling = sold.Length == 0 ? 0m : 100m * (sold.Length - whole.Length) / sold.Length;
        decimal fall = main.Max(g => g.Fall);
        bool[] marks =
        [
            Mark(1, main.Average(g => g.Percent) >= 1.5m, $"mean gap over the same rule in idle USDT is {main.Average(g => g.Percent):0.00} %, at least 1.50 % wanted"),
            Mark(2, main.Min(g => g.Percent) >= -1m, $"worst coin {main.Min(g => g.Percent):0.00} %, not below -1.00 % wanted"),
            Mark(3, dear.Average(g => g.Percent) > 0m && late.Average(g => g.Percent) > 0m, $"mean gap {dear.Average(g => g.Percent):0.00} % with three times the slippage and {late.Average(g => g.Percent):0.00} % one hour late, both above 0 wanted"),
            Mark(4, drift <= 0.5m && filling <= 1m, $"with the future sold the account was never more than {drift:0.000} % off the ticket, at most 0.500 % wanted; {filling:0.00} % of these hours were still filling, at most 1 % wanted"),
            Mark(5, rolled.Length > 0 && Tickets.Average(rolled) <= 0.4m, $"{rolled.Length} tickets held to the switch fell short by {Tickets.Average(rolled):0.000} % on average, at most 0.400 % wanted"),
            Mark(6, run.Liquidations == 0 && fall <= 6m, $"{run.Liquidations} liquidations, and the gap never fell more than {fall:0.00} % from its best, at most 6.00 % wanted"),
        ];
        Print($"{marks.Count(m => m)} of {marks.Length} marks met");
        return marks.All(m => m) ? 0 : 1;
    }

    private static (Replay Run, Gap[] Gaps) Compare(Dictionary<string, string> options, string name, string idleName, decimal extra)
    {
        string catalog = Program.Need(options, "catalog");
        Replay run = Replay.Load(Program.Need(options, name), catalog, Program.From(options), extra);
        Replay idle = Replay.Load(Program.Need(options, idleName), catalog, Program.From(options), extra);
        long until = options.TryGetValue("to", out string? to) ? Markets.At(DateOnly.ParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture)) : long.MaxValue;
        Gap[] gaps = [.. run.Codes.Select(c => Tool.Gap.Of(c, run, idle, until))];
        Print($"{run.RunId} against {idle.RunId}{(to is null ? "" : $" until {to}")}, gap in % (difference of logarithms)");
        foreach (Gap g in gaps)
        {
            Print($"  {g.Coin,-4}  {g.Percent,6:0.00}  of it lower fees {g.Fees,5:0.00}  deepest fall {g.Fall,5:0.00}  against USDT at 4 % a year {g.Percent - g.Interest,6:0.00}  years out {g.Years:0.00}");
        }

        foreach (Gap g in gaps.Where(_ => run.Tickets.Count > 0))
        {
            Print($"  {g.Coin,-4}  {g.Percent,6:0.00}  = {g.Tickets:0.00} earned on tickets + {g.IdleFees:0.00} fees the USDT account paid + {g.Rest:0.00} timing of fills");
        }

        Print($"  mean  {gaps.Average(g => g.Percent),6:0.00}  of it lower fees {gaps.Average(g => g.Fees),5:0.00}                       against USDT at 4 % a year {gaps.Average(g => g.Percent - g.Interest),6:0.00}  coins ahead {gaps.Count(g => g.Percent > 0m)} of {gaps.Length}");
        return (run, gaps);
    }

    private static bool Mark(int number, bool passed, FormattableString text)
    {
        Console.WriteLine($"{(passed ? "PASS" : "FAIL")} mark {number}: {FormattableString.Invariant(text)}");
        return passed;
    }

    private static void Print(FormattableString line) => Console.WriteLine(FormattableString.Invariant(line));
}
