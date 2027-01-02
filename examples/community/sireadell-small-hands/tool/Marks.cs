using System.Globalization;

namespace Sireadell.SmallHands.Tool;

/// <summary>The six pass marks of the frozen notes, from the two batches of three arms.</summary>
internal static class Marks
{
    private static readonly string[] Arms = ["small trades", "large trades", "any trade size"];
    private static readonly DateTimeOffset Cut = new(2023, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static int Run(Dictionary<string, string> options)
    {
        string root = options.GetValueOrDefault("reports") ?? throw new ArgumentException("--reports is required.");
        Outcome[] btc = Load(root, "small-hands-btc", "BTC");
        Outcome[] eth = Load(root, "small-hands-eth", "ETH");
        Console.WriteLine();
        Mark(1, btc[0].Trades.Count >= 40 && btc[1].Trades.Count >= 40, $"BTC closed trades: small {btc[0].Trades.Count}, large {btc[1].Trades.Count} (at least 40 each wanted)");
        Mark(2, Mean(btc[0]) > 0m, $"BTC average trade of the small arm {Mean(btc[0]):0.0000} R");
        Mark(3, Mean(btc[0]) > Mean(btc[1]) && Mean(btc[0]) > Mean(btc[2]), $"BTC small {Mean(btc[0]):0.0000} R, large {Mean(btc[1]):0.0000} R, any {Mean(btc[2]):0.0000} R");
        bool halves = true;
        foreach ((string label, bool late) in new[] { ("2020 to 2022", false), ("2023 to 2025", true) })
        {
            decimal[] m = btc.Select(o => o.Trades.Where(t => (t.Opened >= Cut) == late).Average(t => t.R)).ToArray();
            bool ok = m[0] > 0m && m[0] > m[1] && m[0] > m[2];
            halves &= ok;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {label}: small {m[0]:0.0000} R ({btc[0].Trades.Count(t => (t.Opened >= Cut) == late)} trades), large {m[1]:0.0000} R, any {m[2]:0.0000} R, marks 2 and 3 {(ok ? "hold" : "do not hold")}"));
        }

        Mark(4, halves, $"marks 2 and 3 in each half");
        Mark(5, btc[0].Drawdown < 15m, $"BTC maximum drawdown {btc[0].Drawdown:0.00} % (under 15 wanted)");
        bool same = Math.Sign(Mean(btc[0]) - Mean(btc[1])) == Math.Sign(Mean(eth[0]) - Mean(eth[1]))
            && Math.Sign(Mean(btc[0]) - Mean(btc[2])) == Math.Sign(Mean(eth[0]) - Mean(eth[2]));
        Mark(6, same, $"small minus large: BTC {Mean(btc[0]) - Mean(btc[1]):+0.0000;-0.0000}, ETH {Mean(eth[0]) - Mean(eth[1]):+0.0000;-0.0000}; small minus any: BTC {Mean(btc[0]) - Mean(btc[2]):+0.0000;-0.0000}, ETH {Mean(eth[0]) - Mean(eth[2]):+0.0000;-0.0000}");
        return 0;
    }

    private static Outcome[] Load(string root, string batch, string coin)
    {
        Outcome[] arms = new Outcome[Arms.Length];
        for (int i = 0; i < Arms.Length; i++)
        {
            arms[i] = Results.Read(root, batch, i);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{coin} {Arms[i],-15} closed trades {arms[i].Trades.Count,3}  average {Mean(arms[i]),8:0.0000} R  return {arms[i].Return,7:0.00} %  drawdown {arms[i].Drawdown:0.00} %  fees {arms[i].Fees:0} USDT"));
        }

        return arms;
    }

    private static decimal Mean(Outcome o) => o.Trades.Average(t => t.R);

    private static void Mark(int number, bool passed, FormattableString text) =>
        Console.WriteLine($"{(passed ? "PASS" : "FAIL")} mark {number}: {text.ToString(CultureInfo.InvariantCulture)}");
}
