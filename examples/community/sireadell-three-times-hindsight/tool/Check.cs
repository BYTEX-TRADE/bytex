using System.Globalization;

namespace Sireadell.ThreeTimesHindsight.Tool;

/// <summary>
/// <c>check</c> replays a saved run from its fills and says whether the Engine's figures hold; <c>money</c> judges pass
/// marks 5 and 6 from the submitted run and buy and hold.
/// </summary>
internal static class Check
{
    public static int Run(Dictionary<string, string> options)
    {
        Replay run = Load(options, "result", Enum.Parse<SwitchRule>(options.GetValueOrDefault("rule", "Bucket"), ignoreCase: true));
        decimal gap = 0m;
        int compared = 0;
        foreach (Point point in run.Points)
        {
            if (run.EngineCurve.TryGetValue(point.At, out decimal engine))
            {
                gap = Math.Max(gap, Math.Abs(engine - point.Equity));
                compared++;
            }
        }

        // The Engine rounds each fee and payment to the currency's own precision, so a cent is allowed over the whole run.
        bool[] checks =
        [
            Say(compared == run.Points.Count && gap <= 0.01m, $"equity curve: {compared} of {run.Points.Count} candle times compared, largest gap {gap:0.########} USDT"),
            Say(run.FillsInside == run.Fills.Count, $"fills inside their candle: {run.FillsInside} of {run.Fills.Count}"),
            Say(run.WrongFees == 0, $"fees at the stated rates: {run.Fills.Count - run.WrongFees} of {run.Fills.Count}"),
            Say(run.WrongFunding == 0, $"funding booked as short x rate x last price: {run.Payments} payments, {run.WrongFunding} wrong"),
            Say(run.Liquidations == 0, $"liquidations: {run.Liquidations}"),
        ];
        Print($"orders not filled in full: {run.Unfilled}; payments that met unequal legs: {run.Unequal}, by at most {100m * run.MostUnmatched:0.000} % of equity; payments that met another state than the rule's: {run.OutOfStep} of {run.Payments}");
        Print($"largest short side {100m * run.MostShort:0.0} % of equity, above 100 % at {run.AboveEquity} of {run.Points.Count} candle times; largest net position {100m * run.MostNet:0.00} % of equity");
        Performance whole = Whole(run);
        Print($"return {whole.ReturnPercent:0.00} %, max drawdown {whole.DrawdownPercent:0.00} %, return / drawdown {whole.Ratio:0.00}, a year {100 * (Math.Pow((double)(1m + (whole.ReturnPercent / 100m)), 1 / Years(run)) - 1):0.00} %");

        Print($"in % of starting equity");
        Print($"coin   funding    fees  prices     sum");
        for (int i = 0; i < run.Codes.Length; i++)
        {
            Row(run.Codes[i], [.. run.Sums.Where(s => s.Key.Coin == i).Select(s => s.Value)], run.StartCash);
        }

        Row("all", [.. run.Sums.Values], run.StartCash);
        Print($"year   funding    fees  prices     sum  return %  max drawdown %  fills");
        for (int from = 0; from < run.Points.Count;)
        {
            int year = Year(run.Points[from].At);
            int to = from;
            while (to < run.Points.Count && Year(run.Points[to].At) == year)
            {
                to++;
            }

            Performance p = Performance.Of(from == 0 ? run.StartCash : run.Points[from - 1].Equity, run.Points.Skip(from).Take(to - from).Select(q => q.Equity));
            CoinSum[] rows = [.. run.Sums.Where(s => s.Key.Year == year).Select(s => s.Value)];
            Print($"{year}  {Of(rows, run.StartCash)}  {p.ReturnPercent,8:0.00}  {p.DrawdownPercent,14:0.00}  {run.Fills.Count(f => Year(f.At) == year),5}");
            from = to;
        }

        return checks.All(c => c) ? 0 : 1;
    }

    public static int Money(Dictionary<string, string> options)
    {
        Performance rule = Whole(Load(options, "bucket", SwitchRule.Bucket));
        Performance hold = Whole(Load(options, "hold", SwitchRule.CoinOnly));
        Print($"bucket        return {rule.ReturnPercent,8:0.00} %  max drawdown {rule.DrawdownPercent,6:0.00} %  return / drawdown {rule.Ratio:0.00}");
        Print($"buy and hold  return {hold.ReturnPercent,8:0.00} %  max drawdown {hold.DrawdownPercent,6:0.00} %  return / drawdown {hold.Ratio:0.00}");
        bool five = Mark(5, rule.ReturnPercent > 0m && rule.DrawdownPercent <= 4m, "net return above zero with a maximum drawdown of at most 4 %");
        return Mark(6, rule.Beats(hold), "return / drawdown above buying and holding the same coins at the same size") && five ? 0 : 1;
    }

    private static Replay Load(Dictionary<string, string> options, string name, SwitchRule rule) => Replay.Load(
        Program.Need(options, name), Program.Need(options, "catalog"), rule,
        decimal.Parse(options.GetValueOrDefault("fee", "0.0015"), NumberStyles.Float, CultureInfo.InvariantCulture));

    private static Performance Whole(Replay run) => Performance.Of(run.StartCash, run.Points.Select(p => p.Equity));

    private static double Years(Replay run) => (run.Points[^1].At - run.Points[0].At) / (365.25 * 86_400e9);

    private static void Row(string name, CoinSum[] rows, decimal cash) => Print($"{name,-4}  {Of(rows, cash)}");

    private static string Of(CoinSum[] rows, decimal cash)
    {
        decimal funding = 100m * rows.Sum(r => r.Funding) / cash;
        decimal fees = 100m * rows.Sum(r => r.Fees) / cash;
        decimal prices = 100m * rows.Sum(r => r.Prices) / cash;
        return FormattableString.Invariant($"{funding,8:0.00}  {-fees,6:0.00}  {prices,6:0.00}  {funding - fees + prices,6:0.00}");
    }

    private static bool Say(bool passed, FormattableString text)
    {
        Console.WriteLine((passed ? "PASS " : "FAIL ") + FormattableString.Invariant(text));
        return passed;
    }

    private static bool Mark(int number, bool passed, string text)
    {
        Console.WriteLine($"{(passed ? "PASS" : "FAIL")} mark {number}: {text}");
        return passed;
    }

    /// <summary>A candle is stamped at its end, so the one stamped at midnight on 1 January belongs to the year before.</summary>
    private static int Year(long at) => DateTimeOffset.FromUnixTimeMilliseconds((at / 1_000_000L) - 1).UtcDateTime.Year;

    private static void Print(FormattableString line) => Console.WriteLine(FormattableString.Invariant(line));
}
