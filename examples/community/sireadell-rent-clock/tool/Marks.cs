using System.Globalization;
using System.Text.Json;

namespace Sireadell.RentClock.Tool;

/// <summary>One closed trade: its result in R after fees, in USDT, and the hours it was held.</summary>
internal readonly record struct Trade(decimal R, decimal Usdt, decimal Hours, DateTimeOffset Opened);

/// <summary>
/// Scores the runs. R is the filled size times the distance from the fill to the stop sent with that fill, both read from
/// the saved result, so nothing here depends on the strategy's own idea of R.
/// </summary>
internal static class Marks
{
    private static readonly string[] Days = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];

    public static int Run(Dictionary<string, string> options)
    {
        if (options.TryGetValue("result", out string? single))
        {
            Print("run", Read(single));
            return 0;
        }

        string root = options.GetValueOrDefault("reports") ?? throw new ArgumentException("--reports or --result is required.");
        string[] arms = ["rent", "no rent", "breakeven check", "fixed clock"];
        Dictionary<string, (List<Trade> Trades, decimal Drawdown)> runs = [];
        for (int i = 0; i < arms.Length; i++)
        {
            runs[arms[i]] = Read(Result(root, "rent-clock-arms", i));
            Print(arms[i], runs[arms[i]]);
        }

        // The days batch holds rent and fixed clock in turn, Tuesday to Sunday. Monday is the arms batch.
        List<(string Day, decimal Gap)> gaps = [("mon", Average(runs["rent"]) - Average(runs["fixed clock"]))];
        for (int d = 1; d < Days.Length; d++)
        {
            var rent = Read(Result(root, "rent-clock-days", (d - 1) * 2));
            var clock = Read(Result(root, "rent-clock-days", ((d - 1) * 2) + 1));
            Print(Days[d] + ", rent", rent);
            Print(Days[d] + ", fixed clock", clock);
            gaps.Add((Days[d], Average(rent) - Average(clock)));
        }

        var main = runs["rent"];
        var none = runs["no rent"];
        decimal gap = gaps[0].Gap;
        int same = gaps.Count(g => Math.Sign(g.Gap) == Math.Sign(gap));
        bool all = true;
        Console.WriteLine();
        Mark(1, gap >= 0.05m, $"average R above the fixed clock by {gap:0.0000} (at least 0.05 wanted)");
        Mark(2, PerHour(main) > PerHour(none), $"net USDT per hour held {PerHour(main):0.000} against {PerHour(none):0.000} without rent");
        Mark(3, main.Drawdown <= none.Drawdown, $"maximum drawdown {main.Drawdown:0.00} % against {none.Drawdown:0.00} % without rent");
        Mark(4, same >= 5, $"mark 1 has the same sign on {same} of 7 weekdays: {string.Join(", ", gaps.Select(g => string.Create(CultureInfo.InvariantCulture, $"{g.Day} {g.Gap:+0.000;-0.000}")))}");
        Mark(5, main.Trades.Count >= 80, $"{main.Trades.Count} closed trades (at least 80 wanted)");

        Console.WriteLine();
        Console.WriteLine("The ten largest winners without rent, and the trade the rent run opened at the same hour:");
        foreach (Trade t in none.Trades.OrderByDescending(t => t.R).Take(10))
        {
            Trade? twin = main.Trades.Where(m => m.Opened == t.Opened).Select(m => (Trade?)m).FirstOrDefault();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {t.Opened:yyyy-MM-dd}: {t.R:+0.00;-0.00} R in {t.Hours:0} h; with rent {(twin is { } w ? string.Create(CultureInfo.InvariantCulture, $"{w.R:+0.00;-0.00} R in {w.Hours:0} h") : "no trade opened then")}"));
        }

        return all ? 0 : 1;

        void Mark(int number, bool passed, FormattableString text)
        {
            all &= passed;
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")} mark {number}: {text.ToString(CultureInfo.InvariantCulture)}");
        }
    }

    private static string Result(string root, string batch, int index) =>
        Path.Combine(root, string.Create(CultureInfo.InvariantCulture, $"{batch}-{index:000}"), "result.json");

    private static decimal Average((List<Trade> Trades, decimal Drawdown) run) => run.Trades.Average(t => t.R);

    private static decimal PerHour((List<Trade> Trades, decimal Drawdown) run) => run.Trades.Sum(t => t.Usdt) / run.Trades.Sum(t => t.Hours);

    private static void Print(string name, (List<Trade> Trades, decimal Drawdown) run) => Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{name,-18} trades {run.Trades.Count,3}  average {Average(run),7:0.0000} R  net {run.Trades.Sum(t => t.Usdt),9:0} USDT  drawdown {run.Drawdown:0.00} %  average hold {run.Trades.Average(t => t.Hours),6:0.0} h  net per hour {PerHour(run),6:0.000}"));

    private static (List<Trade> Trades, decimal Drawdown) Read(string path)
    {
        using JsonDocument file = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = file.RootElement;
        Dictionary<long, decimal> stops = [];
        foreach (JsonElement order in root.GetProperty("orders").EnumerateArray())
        {
            if (order.GetProperty("type").GetString() == "stopMarket")
            {
                stops.TryAdd(order.GetProperty("createdTime").GetInt64(), Number(order.GetProperty("triggerPrice").GetString()!));
            }
        }

        List<Trade> trades = [];
        foreach (JsonElement p in root.GetProperty("positions").EnumerateArray())
        {
            if (p.GetProperty("side").GetString() != "flat")
            {
                throw new InvalidOperationException($"{path}: a trade is still open at the end.");
            }

            long opened = p.GetProperty("tsOpened").GetInt64();
            decimal risk = (p.GetProperty("avgPxOpen").GetDecimal() - stops[opened]) * Number(p.GetProperty("peakQuantity").GetString()!);
            decimal usdt = Number(p.GetProperty("realizedPnl").GetString()!.Split(' ')[0]);
            trades.Add(new Trade(usdt / risk, usdt, (p.GetProperty("tsClosed").GetInt64() - opened) / 3_600_000_000_000m,
                DateTimeOffset.FromUnixTimeMilliseconds(opened / 1_000_000)));
        }

        JsonElement account = root.GetProperty("currencies").EnumerateArray().First(c => c.GetProperty("currency").GetString() == "USDT");
        return (trades, account.GetProperty("maxDrawdownPercent").GetDecimal());
    }

    private static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
}
