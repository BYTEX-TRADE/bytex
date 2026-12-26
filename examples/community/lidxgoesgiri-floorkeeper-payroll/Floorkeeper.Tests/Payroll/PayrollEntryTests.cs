using System.Globalization;
using System.Text.Json.Nodes;
using Floorkeeper.Strategies.Payroll;
using Floorkeeper.Tests.Entry;
using Floorkeeper.Tool.Runs;
using static Floorkeeper.Tests.Entry.RunRows;

namespace Floorkeeper.Tests.Payroll;

public sealed class PayrollEntryTests
{
    /// <summary>The money at the start of every treasury.</summary>
    private const decimal _treasury = 150_000m;

    /// <summary>The strategy saves up for the wages, the venue takes them. Nothing but this ties the two settings together.</summary>
    [Fact]
    public void Wage_and_months_match_the_module()
    {
        string[] payrolls = [.. EntryFiles.Configs().Where(json => json.Contains(typeof(PayrollGuard).FullName!, StringComparison.Ordinal))];

        Assert.Equal(2, payrolls.Length);
        Assert.All(payrolls, json =>
        {
            JsonNode run = JsonNode.Parse(json)!;
            JsonNode saved = run["strategies"]![0]!["payload"]!;
            JsonNode taken = run["venues"]![0]!["modules"]![0]!["parameters"]!;
            Assert.Equal(Number(taken["amount"]!.GetValue<string>()), saved["wage"]!.GetValue<decimal>());
            Assert.Equal(Number(taken["months"]!.GetValue<string>()), saved["months"]!.GetValue<int>());
        });
    }

    /// <summary>payrolls-125.csv holds treasuries of 1.25 times their wages, and the page shows that number next to the file.</summary>
    [Theory]
    [InlineData("payrolls-125", "1.25")]
    [InlineData("payrolls-150", "1.50")]
    [InlineData("payrolls-200", "2.00")]
    public void Tables_are_named_after_the_money_in_them(string name, string treasury)
    {
        decimal money = RunFile.Read($"{Folder()}/backtest.json").StartingBalance;
        int charges = Array.IndexOf(RunTable.Header(isCash: true).Split(','), "charges");

        Assert.All(File.ReadLines($"{Folder()}/tables/{name}.csv").Skip(1), row => Assert.Equal(treasury, Ratio(money, -Number(row.Split(',')[charges]))));
        string[] shown = [.. File.ReadLines($"{Folder()}/STUDY.md")
            .Where(line => line.EndsWith($"`tables/{name}-summary.csv` |", StringComparison.Ordinal) && !line.Contains('%', StringComparison.Ordinal))];
        Assert.NotEmpty(shown);
        Assert.All(shown, row => Assert.Equal($"{treasury} times the wages", row.Split('|')[2].Trim()));
    }

    /// <summary>The first table: the treasury of every October, with the money left and, in brackets, the maximum drawdown.</summary>
    [Fact]
    public void README_opens_with_every_October()
    {
        Treasury[] octobers = [.. EtherTreasuries().Where(treasury => treasury.Opened.EndsWith("-10", StringComparison.Ordinal))];
        string[] page = File.ReadAllLines($"{Folder()}/README.md");

        Assert.Equal(6, octobers.Length);
        Assert.All(octobers, treasury => Assert.Contains(
            $"| 1 October {treasury.Opened[..4]} | {Text(treasury.Ether)} | {Shown(treasury.Without)} | {Shown(treasury.With)} | {Shown(treasury.Dollars)} |",
            page));
    }

    /// <summary>The second table: all ether treasuries, by what ether did in their year.</summary>
    [Fact]
    public void README_shows_all_ether_treasuries()
    {
        Treasury[] all = EtherTreasuries();
        string[] page = File.ReadAllLines($"{Folder()}/README.md");
        void Row(string what, Func<Treasury, bool> isCounted, Func<string[][], string> figure)
        {
            Treasury[] treasuries = [.. all.Where(isCounted)];
            Assert.Contains(
                $"| {string.Format(CultureInfo.InvariantCulture, what, treasuries.Length)} | {figure([.. treasuries.Select(treasury => treasury.Without)])} | {figure([.. treasuries.Select(treasury => treasury.With)])} | {figure([.. treasuries.Select(treasury => treasury.Dollars)])} |",
                page);
        }

        Row("Ran out of money before all wages were paid", _ => true, rows => rows.Count(IsShort).ToString(CultureInfo.InvariantCulture));
        Row("Median when ether rose by half or more ({0} treasuries)", treasury => treasury.Ether >= 1.5m, rows => Text(Middle(rows.Select(Share))));
        Row("Median when it rose by less ({0} treasuries)", treasury => treasury.Ether is >= 1m and < 1.5m, rows => Text(Middle(rows.Select(Share))));
        Row("Median when it fell ({0} treasuries)", treasury => treasury.Ether < 1m, rows => Text(Middle(rows.Select(Share))));
        Row("Median of all {0}", _ => true, rows => Text(Middle(rows.Select(Share))));
        Row("Mean", _ => true, rows => Text(rows.Average(Share)));
        Row("The worst tenth left at most", _ => true, rows => Text(WorstTenth([.. rows.Select(Share)])));
        Row("The worst treasury left", _ => true, rows => Text(rows.Min(Share)));
        Row("Maximum drawdown, median (deepest)", _ => true, Drawdowns);
    }

    /// <summary>What the medians do not say: in how many treasuries one way left more money than another.</summary>
    [Fact]
    public void README_counts_the_ether_treasuries()
    {
        Treasury[] all = EtherTreasuries();
        Treasury[] rose = [.. all.Where(treasury => treasury.Ether >= 1.5m)], fell = [.. all.Where(treasury => treasury.Ether < 1m)], others = [.. all.Except(rose)];

        static bool IsSecond(Treasury treasury) => Money(treasury.With) > Math.Min(Money(treasury.Without), Money(treasury.Dollars));
        AssertReadmeSays($"Without such a rise the simplest plan, all wages in dollars on the first day, left more than the guard in {others.Count(treasury => Money(treasury.Dollars) > Money(treasury.With))} of the {others.Length} treasuries below.");
        AssertReadmeSays(
            $"When ether rose by half or more, the guard left more than the dollars in {rose.Count(treasury => Money(treasury.With) > Money(treasury.Dollars))} of {rose.Length} treasuries, "
            + $"and less than no guard in {All(rose.Count(treasury => Money(treasury.With) < Money(treasury.Without)), rose)}. "
            + $"When it fell, the guard left more than no guard in {fell.Count(treasury => Money(treasury.With) > Money(treasury.Without))} of {fell.Length}, "
            + $"and less than the dollars in {All(fell.Count(treasury => Money(treasury.With) < Money(treasury.Dollars)), fell)}. "
            + $"In none of the {all.Length} did the guard leave the most: it came second in {all.Count(IsSecond)} of them and last in {all.Count(treasury => !IsSecond(treasury))}.");
        Assert.DoesNotContain(all, treasury => Money(treasury.With) >= Math.Max(Money(treasury.Without), Money(treasury.Dollars)));

        decimal More(Treasury treasury) => Money(treasury.With) - Money(treasury.Dollars);
        Treasury[] early = [.. all.Where(treasury => string.CompareOrdinal(treasury.Opened, "2021") < 0)], later = [.. all.Where(treasury => string.CompareOrdinal(treasury.Opened, "2023") > 0)];
        Assert.InRange(early.Sum(More) / all.Sum(More), 0.95m, 1m);
        AssertReadmeSays(
            $"Nearly all of its lead over the dollars in the mean comes from the {early.Length} treasuries opened in 2020; "
            + $"for those opened since 2023 the means are {Text(later.Average(treasury => Share(treasury.With)))} and {Text(later.Average(treasury => Share(treasury.Dollars)))}.");

        Treasury[] deeper = [.. all.Where(treasury => Drawdown(treasury.With) > Drawdown(treasury.Without))];
        AssertReadmeSays(
            $"The drawdown was deeper with the guard than without it in {deeper.Length} of the {all.Length}, "
            + $"and {deeper.Count(treasury => treasury.Ether > 1m)} of these were years in which ether rose");
    }

    /// <summary>The years without a crash like the one of March 2020, which the setting was made for.</summary>
    [Fact]
    public void README_says_how_the_guard_did_since_2023()
    {
        Treasury[] later = [.. EtherTreasuries().Where(treasury => string.CompareOrdinal(treasury.Opened, "2023") > 0)];

        Assert.DoesNotContain(later, treasury => IsShort(treasury.With));
        AssertReadmeSays(
            $"All {later.Length} treasuries opened since 2023 paid every wage with the guard, and {later.Count(treasury => IsShort(treasury.Without))} of them ran out of money without it. "
            + $"The guard left less than no guard in {later.Count(treasury => Money(treasury.With) < Money(treasury.Without))} of the {later.Length}, "
            + $"and less than the dollars in {later.Count(treasury => Money(treasury.With) < Money(treasury.Dollars))}.");
    }

    /// <summary>The page is about ether and says in one sentence how all coins did.</summary>
    [Fact]
    public void README_says_how_all_coins_did()
    {
        string[] with = Summary("guard"), without = Summary("none");

        AssertReadmeSays($"On [ten coins](STUDY.md) the guard paid every wage in {(with[4] == "0" ? "all " : "")}{with[2]} treasuries, after its rules had been changed until it did. Without it {without[4]} of them ran out of money.");
    }

    /// <summary>The Engine cannot close the largest treasuries, and they move every average they are in.</summary>
    [Fact]
    public void STUDY_says_how_much_of_the_money_is_in_a_few_treasuries()
    {
        string[][] rows = [.. File.ReadLines($"{Folder()}/tables/payrolls-125.csv").Skip(1).Select(row => row.Split(','))];
        int openAtEnd = Array.IndexOf(RunTable.Header(isCash: true).Split(','), "open_at_end");
        // Too large without the guard or with it: both runs of the treasury count, or the two shares would be about different treasuries.
        HashSet<(string Coin, string Opened)> large = [.. rows.Where(row => row[openAtEnd] == "yes").Select(row => (row[0], row[1]))];
        string InLarge(string setting) => $"{100m * rows.Where(row => row[2] == setting && large.Contains((row[0], row[1]))).Sum(Money) / rows.Where(row => row[2] == setting).Sum(Money):0}%";

        Assert.Contains(
            $"{large.Count} of the {rows.Length / 2} grew too large to be sold in an hour, and they hold {InLarge("none")} of all the money left without the guard and {InLarge("guard")} with it.",
            File.ReadAllText($"{Folder()}/STUDY.md"),
            StringComparison.Ordinal);
    }

    /// <summary>Nobody picked the coins of the test: they are the first of the ranking with no reason to be left out.</summary>
    [Fact]
    public void STUDY_tests_the_largest_coins_that_were_not_used_before()
    {
        string[][] pairs = [.. File.ReadLines($"{Folder()}/tables/volume-2020-01.csv").Skip(1).Select(row => row.Split(','))];
        string[] coins = [.. pairs.Where(pair => pair[3] is "" or "in the test").Take(20).Select(pair => pair[1][..^"USDT".Length])];

        Assert.Equal(pairs.OrderByDescending(pair => Number(pair[2])), pairs);
        Assert.Equal(coins, pairs.Where(pair => pair[3] == "in the test").Select(pair => pair[1][..^"USDT".Length]));
        Assert.Contains($"ranks all {pairs.Length} pairs of that month. The 20 are {string.Join(", ", coins[..^1])} and {coins[^1]}.", File.ReadAllText($"{Folder()}/STUDY.md"), StringComparison.Ordinal);
    }

    /// <summary>Added up from the trades, so the count does not rest on the balance the Engine reports.</summary>
    [Fact]
    public void README_counts_the_wages_the_cash_covered() => AssertReadmeSays(
        $"Without the guard the treasury of the picture paid {Covered("compare/eth-no-guard/result.json")} wages in full, with it {Covered("result.json")}.");

    /// <summary>The same drawdown once more, from the report that the command line of the Engine wrote.</summary>
    [Theory]
    [InlineData("result.json", "guard")]
    [InlineData("compare/eth-no-guard/result.json", "none")]
    public void The_drawdown_without_wages_follows_from_the_equity_curve(string file, string setting)
    {
        JsonNode result = JsonNode.Parse(File.ReadAllText($"{Folder()}/{file}"))!;
        (long Time, decimal Amount)[] Points(JsonNode? list, string amount) => [.. list!.AsArray().Select(point => (point!["timestamp"]!.GetValue<long>(), point[amount]!.GetValue<decimal>()))];
        (long Time, decimal Amount)[] wages = Points(result["moduleCharges"], "amount");
        decimal[] worth = [.. Points(result["equityCurves"]!["USDT"], "equity").Select(point => point.Amount - wages.Where(wage => wage.Time <= point.Time).Sum(wage => wage.Amount))];
        decimal deepest = Enumerable.Range(0, worth.Length).Max(i => 1m - (worth[i] / worth.Take(i + 1).Append(_treasury).Max()));

        Assert.Equal(Text(deepest * 100m), Text(DrawdownWithoutWages(Ether("payrolls-125", setting)["2025-10"])));
    }

    private static string Covered(string file)
    {
        JsonNode result = JsonNode.Parse(File.ReadAllText($"{Folder()}/{file}"))!;
        decimal cash = result["currencies"]![0]!["startingBalance"]!.GetValue<decimal>();
        JsonArray paydays = result["moduleCharges"]!.AsArray();
        int covered = paydays.Count(payday =>
        {
            long due = payday!["timestamp"]!.GetValue<long>();
            decimal traded = result["fills"]!.AsArray().Where(fill => fill!["eventTime"]!.GetValue<long>() < due).Sum(fill =>
                ((Field(fill, "side") == "buy" ? -1m : 1m) * Number(Field(fill, "lastQty")) * Number(Field(fill, "lastPx"))) - Number(Field(fill, "commission").Split(' ')[0]));
            decimal paid = paydays.Where(charge => charge!["timestamp"]!.GetValue<long>() <= due).Sum(charge => charge!["amount"]!.GetValue<decimal>());
            return cash + traded + paid >= 0m;
        });
        return $"{covered} of {paydays.Count}";
    }

    private static string Field(JsonNode? node, string field) => node![field]!.GetValue<string>();

    private static void AssertReadmeSays(string sentence) => Assert.Contains(sentence, File.ReadAllText($"{Folder()}/README.md"), StringComparison.Ordinal);

    /// <summary>The ether treasury of every month: without the guard, with it, and with all wages in dollars from the first day.</summary>
    private static Treasury[] EtherTreasuries()
    {
        Dictionary<string, string[]> without = Ether("payrolls-125", "none"), with = Ether("payrolls-125", "guard"), dollars = Ether("eth-wages-in-dollars", "guard");
        // Without wages to pay, the treasury grows as ether does, less the fees.
        Dictionary<string, string[]> alone = Ether("eth-no-wages", "none");
        return [.. without.Keys.Select(month => new Treasury(month, Share(alone[month]), without[month], with[month], dollars[month]))];
    }

    private static Dictionary<string, string[]> Ether(string table, string setting) =>
        File.ReadLines($"{Folder()}/tables/{table}.csv").Select(row => row.Split(',')).Where(row => row[0] == "ETH" && row[2] == setting).ToDictionary(row => row[1]);

    private static string[] Summary(string setting) =>
        File.ReadLines($"{Folder()}/tables/payrolls-125-summary.csv").Single(row => row.StartsWith($"all coins,{setting},", StringComparison.Ordinal)).Split(',');

    private static decimal Share(string[] row) => Money(row) / _treasury;

    private static bool IsShort(string[] row) => row[4].Length > 0;

    private static string All(int count, Treasury[] treasuries) => count == treasuries.Length ? $"all {count}" : $"{count} of {treasuries.Length}";

    /// <summary>Money below zero is what was missing for the wages.</summary>
    private static string Shown(string[] row) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Abs(Money(row)):N0}{(Money(row) < 0m ? " short" : "")} ({Drawdown(row):0}%)");

    /// <summary>The folder of the entry: the one with these tables.</summary>
    private static string Folder() => Directory.GetParent(Directory.GetFiles(EntryFiles.Root, "payrolls-125.csv", SearchOption.AllDirectories).Single())!.Parent!.FullName;

    private static string Ratio(decimal money, decimal wages) => (money / wages).ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>The month it was opened in, what one dollar in ether came to in the same year, and its row for each way to run it.</summary>
    private sealed record Treasury(string Opened, decimal Ether, string[] Without, string[] With, string[] Dollars);
}
