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

    private static readonly string[] _header = RunTable.Header(isCash: true).Split(',');

    /// <summary>The strategy saves up for the wages, the venue takes them. Nothing but this ties the two settings together.</summary>
    [Fact]
    public void Wage_and_months_match_the_module()
    {
        string[] payrolls = [.. EntryFiles.Configs().Where(json => json.Contains(typeof(PayrollGuard).FullName!, StringComparison.Ordinal))];

        Assert.Equal(6, payrolls.Length);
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
    [InlineData("test-payrolls-125", "1.25")]
    [InlineData("test-2017-payrolls-125", "1.25")]
    public void Tables_are_named_after_the_money_in_them(string name, string treasury)
    {
        decimal money = RunFile.Read($"{Folder()}/backtest.json").StartingBalance;
        int charges = Array.IndexOf(_header, "charges");

        Assert.All(File.ReadLines($"{Folder()}/tables/{name}.csv").Skip(1), row => Assert.Equal(treasury, Ratio(money, -Number(row.Split(',')[charges]))));
        string[] shown = [.. File.ReadLines($"{Folder()}/STUDY.md")
            .Where(line => line.EndsWith($"`tables/{name}-summary.csv` |", StringComparison.Ordinal) && !line.Contains('%', StringComparison.Ordinal))];
        Assert.NotEmpty(shown);
        Assert.All(shown, row => Assert.Equal($"{treasury} times the wages", row.Split('|')[2].Trim()));
    }

    /// <summary>One treasury for every year, with the money left and, in brackets, the drawdown without the wages.</summary>
    [Fact]
    public void STUDY_shows_every_October()
    {
        Treasury[] octobers = [.. EtherTreasuries().Where(treasury => treasury.Opened.EndsWith("-10", StringComparison.Ordinal))];
        string[] page = File.ReadAllLines($"{Folder()}/STUDY.md");

        Assert.Equal(6, octobers.Length);
        Assert.All(octobers, treasury => Assert.Contains(
            $"| 1 October {treasury.Opened[..4]} | {Text(treasury.Growth)} | {Shown(treasury.Without)} | {Shown(treasury.With)} | {Shown(treasury.Dollars)} |",
            page));
    }

    /// <summary>The treasuries of the first test, and those in ether, by what the coin did in their year.</summary>
    [Fact]
    public void Pages_show_all_treasuries()
    {
        static void Table(string page, Treasury[] all, string header, string coin)
        {
            void Row(string what, Func<Treasury, bool> isCounted, Func<string[][], string> figure) => AssertPageHasRow(page, what, [.. all.Where(isCounted)], figure);

            Assert.Contains($"| {all.Length} treasuries in {header} | No guard | Sold once | Guard | Dollars on day one |", File.ReadAllLines($"{Folder()}/{page}"));
            Row("Missed a wage", _ => true, HowManyAreShort);
            Row($"Median when {coin} rose by half or more ({{0}})", IsUpByHalf, MedianLeft);
            Row("Median when it rose by less ({0})", IsUpByLess, MedianLeft);
            Row("Median when it fell ({0})", IsDown, MedianLeft);
            Row("Median drawdown, wages not counted as a loss", _ => true, rows => Percent(Middle(rows.Select(DrawdownWithoutWages))));
            Row("Deepest drawdown, wages not counted as a loss", _ => true, rows => Percent(rows.Max(DrawdownWithoutWages)));
        }

        Treasury[] ether = EtherTreasuries();
        Table("README.md", TestTreasuries(), $"{TestCoins().Length} other coins", "the coin");
        Table("STUDY.md", ether, "ether", "ether");
        Assert.DoesNotContain(ether, treasury => IsShort(treasury.With));
        AssertPageSays("README.md", $"{ether.Count(treasury => IsShort(treasury.Without))} missed a wage without the guard, and none with it.");
    }

    /// <summary>What the daily check is for, and what it costs: next to the same guard with its first sale only.</summary>
    [Fact]
    public void Pages_say_what_selling_once_leaves_open()
    {
        Treasury[] test = TestTreasuries(), before = TreasuriesBefore(), ether = EtherTreasuries();
        Treasury[] halved = [.. test.Where(treasury => treasury.Growth < 0.5m)], rose = [.. test.Where(IsUpByHalf)], fell = [.. test.Where(IsDown)];
        static int MissedOnce(IEnumerable<Treasury> some) => some.Count(treasury => IsShort(treasury.Once));
        static int BeatsOnce(IEnumerable<Treasury> some) => some.Count(treasury => Money(treasury.With) > Money(treasury.Once));

        Assert.DoesNotContain(halved, treasury => IsShort(treasury.With));
        AssertPageSays(
            "README.md",
            $"Where the coin lost more than half within the year, {MissedOnce(halved)} of the {halved.Length} treasuries that sold once missed a wage, and none with the guard.");
        AssertPageSays(
            "README.md",
            $"With a rise by half or more the treasury that sold once had {MedianLeft([.. rose.Select(treasury => treasury.Once)])} left at the median, and the guard {MedianLeft([.. rose.Select(treasury => treasury.With)])}.");

        Assert.DoesNotContain(test.Concat(before).Concat(ether), treasury => IsShort(treasury.Once) && !(IsDown(treasury) && !IsShort(treasury.With)));
        AssertPageSays(
            "STUDY.md",
            $"{MissedOnce(test)} of the {test.Length} missed a wage that way. In all of them the coin had fallen over the year, and with the guard every wage was paid. "
            + $"The guard left more in {BeatsOnce(test)} of the {test.Length}: in {BeatsOnce(fell)} of the {fell.Length} whose coin fell, and in {BeatsOnce(rose)} of the {rose.Length} in which it rose by half or more.");
        AssertPageSays("STUDY.md", $"{MissedOnce(before)} of the {before.Length} missed a wage that way, and the guard left more in {BeatsOnce(before)}.");
        AssertPageSays("STUDY.md", $"It left more than the treasury that sold once in {BeatsOnce(ether)} of the {ether.Length}.");
    }

    /// <summary>The year of the picture is one of a fall. This is one of a rise.</summary>
    [Fact]
    public void README_shows_a_year_of_a_rise()
    {
        Treasury risen = EtherTreasuries().Single(treasury => treasury.Opened == "2023-10");
        string Left(string[] row) => Money(row).ToString("N0", CultureInfo.InvariantCulture);

        AssertPageSays(
            "README.md",
            $"Opened in October 2023, before ether rose by {Percent((risen.Growth - 1m) * 100m)}, the same treasury ended with {Left(risen.Without)} USDT without the guard, {Left(risen.With)} with it and {Left(risen.Dollars)} with dollars on day one.");
    }

    /// <summary>The Engine counts the wages as a loss. The page says what the treasury lost without them.</summary>
    [Fact]
    public void README_says_what_was_lost_besides_the_wages()
    {
        JsonNode result = JsonNode.Parse(File.ReadAllText($"{Folder()}/result.json"))!;
        decimal lost = _treasury - result["currencies"]![0]!["endingBalance"]!.GetValue<decimal>();
        decimal wages = -result["moduleCharges"]!.AsArray().Sum(charge => charge!["amount"]!.GetValue<decimal>());
        string OfTheStart(decimal money) => Percent(100m * money / _treasury);

        AssertPageSays(
            "README.md",
            $"The Engine counts the wages as a loss, so its report says -{OfTheStart(lost)}. Without them the treasury lost {OfTheStart(lost - wages)}, with a maximum drawdown of {Percent(DrawdownWithoutWages(Rows("payrolls-125", "guard")[("ETH", "2025-10")]))}.");
    }

    /// <summary>The first sale of both plans, in the two years that have runs of their own, and whether they buy coin after it.</summary>
    [Fact]
    public void README_says_how_much_each_plan_sells_at_once()
    {
        static JsonNode[] Orders(string run) => [.. JsonNode.Parse(File.ReadAllText($"{Folder()}/{run}result.json"))!["orders"]!.AsArray().Select(order => order!)];
        static string FirstSale(JsonNode[] orders) => Percent(100m * Number(Field(orders[1], "filledQuantity")) / Number(Field(orders[0], "filledQuantity")));
        static bool BuysBack(JsonNode[] orders) => orders.Skip(1).Any(order => Field(order, "side") == "buy");
        JsonNode[][] guard = [Orders(""), Orders("compare/eth-2023/")], dollars = [Orders("compare/eth-wages-in-dollars/"), Orders("compare/eth-2023-wages-in-dollars/")];

        // Every treasury has one purchase that opens it. The sale that closes it is missing where the coin was too much for the last hour.
        static decimal BoughtBack(string[] row) =>
            Number(row[Array.IndexOf(_header, "orders")]) - Number(row[Array.IndexOf(_header, "coin_sales")]) - (row[Array.IndexOf(_header, "open_at_end")] == "yes" ? 1m : 2m);

        Assert.All(guard, orders => Assert.True(BuysBack(orders)));
        Assert.All(EtherTreasuries(), treasury => Assert.Equal(0m, BoughtBack(treasury.Dollars)));
        // The first sale can bring in more than the wages. Late in the year what is over is enough for one small purchase.
        Assert.All(TestTreasuries().Concat(TreasuriesBefore()), treasury => Assert.InRange(BoughtBack(treasury.Dollars), 0m, 1m));
        AssertPageSays(
            "README.md",
            $"But it sells about {Assert.Single(dollars.Select(FirstSale).Distinct())} of the coin at once and buys next to none back. "
            + $"The guard sells about {Assert.Single(guard.Select(FirstSale).Distinct())} at first, and buys some back when the coin rises.");
    }

    /// <summary>What the guard gains next to dollars on day one when the coin rises by half or more, what it loses when it does not, and the chance at which the two are even.</summary>
    [Fact]
    public void Pages_say_how_likely_a_rise_must_be()
    {
        static decimal Lead(Treasury treasury) => (Money(treasury.With) - Money(treasury.Dollars)) / _treasury;
        static (decimal Gain, decimal Loss, decimal Chance) Odds(Treasury[] all, Func<IEnumerable<decimal>, decimal> one)
        {
            decimal gain = one(all.Where(IsUpByHalf).Select(Lead)), loss = -one(all.Where(treasury => !IsUpByHalf(treasury)).Select(Lead));
            return (gain, loss, 100m * loss / (gain + loss));
        }

        static string Came(Treasury[] all) => Percent(100m * all.Count(IsUpByHalf) / all.Length);
        Treasury[] ether = EtherTreasuries(), test = TestTreasuries(), before = TreasuriesBefore();
        void Row(string what, Treasury[] all)
        {
            (decimal gain, decimal loss, decimal chance) = Odds(all, Middle);
            Assert.Contains($"| {all.Length} {what} | {Text(gain)} more | {Text(loss)} less | {Percent(chance)} | {Came(all)} |", File.ReadAllLines($"{Folder()}/STUDY.md"));
        }

        Row("in ether", ether);
        Row("in the first test", test);
        Row("in the second test", before);
        Assert.InRange(Odds(ether, Middle).Chance, 22.5m, 27.5m);
        Assert.InRange(Odds(test, Middle).Chance, 22.5m, 27.5m);
        Assert.InRange(Odds(before, Middle).Chance, 32.5m, 35m);
        AssertPageSays(
            "README.md",
            $"With a rise by half or more it left {Text(Odds(test, Middle).Gain)} of the starting money more than dollars on day one, at the median, and without one {Text(Odds(test, Middle).Loss)} less. "
            + "So such a rise [needs a chance of about one in four](STUDY.md#how-likely-a-rise-must-be), and of one in three by the second test. "
            + $"It came in {Came(test)} of the {test.Length} treasuries, and in only {Came(before)} of the {before.Length} in [the second test](STUDY.md#the-result-of-this-test), where the coin fell in {before.Count(IsDown)}.");

        static int LeftLess(Treasury[] all) => all.Count(treasury => Money(treasury.With) < Money(treasury.Dollars));
        AssertPageSays("STUDY.md", $"Over all treasuries the dollars left more, in {LeftLess(test)} of the {test.Length} of the first test and in {LeftLess(before)} of the {before.Length} of the second.");

        Treasury[] steep = [.. test.Where(treasury => treasury.Growth >= 5m)];
        Assert.True(steep.Sum(Lead) > test.Sum(Lead));
        AssertPageSays(
            "STUDY.md",
            $"By the averages a chance of {Percent(Odds(test, Enumerable.Average).Chance)} would do in the first test. But the {steep.Length} treasuries whose coin rose fivefold or more hold more than the whole lead of the guard there.");
    }

    /// <summary>What the medians do not say: in how many treasuries one way left more money than another.</summary>
    [Fact]
    public void STUDY_counts_the_ether_treasuries()
    {
        Treasury[] all = EtherTreasuries();
        Treasury[] rose = [.. all.Where(IsUpByHalf)], fell = [.. all.Where(IsDown)];

        static bool IsSecond(Treasury treasury) => Money(treasury.With) > Math.Min(Money(treasury.Without), Money(treasury.Dollars));
        Assert.DoesNotContain(all, treasury => Money(treasury.With) >= Math.Max(Money(treasury.Without), Money(treasury.Dollars)));
        Assert.DoesNotContain(fell, BeatsDollars);
        AssertPageSays(
            "STUDY.md",
            $"Next to no guard and dollars on day one, the guard left the most in none of the {all.Length}: it came second in {all.Count(IsSecond)} and last in {all.Count(treasury => !IsSecond(treasury))}. "
            + $"It left more than the dollars in {rose.Count(BeatsDollars)} of the {rose.Length} in which ether rose by half or more, and in none of the {fell.Length} in which it fell.");

        decimal More(Treasury treasury) => Money(treasury.With) - Money(treasury.Dollars);
        Treasury[] early = [.. all.Where(treasury => string.CompareOrdinal(treasury.Opened, "2021") < 0)];
        Assert.InRange(early.Sum(More) / all.Sum(More), 0.95m, 1m);
        AssertPageSays("STUDY.md", $"In the mean the guard is ahead of the dollars, and nearly all of that lead comes from the {early.Length} treasuries opened in 2020.");
    }

    /// <summary>The years without a crash like the one of March 2020, which the setting was made for.</summary>
    [Fact]
    public void STUDY_says_how_the_guard_did_since_2023()
    {
        Treasury[] later = [.. EtherTreasuries().Where(treasury => string.CompareOrdinal(treasury.Opened, "2023") > 0)];

        Assert.DoesNotContain(later, treasury => IsShort(treasury.With));
        AssertPageSays(
            "STUDY.md",
            $"All {later.Length} ether treasuries opened since 2023 paid every wage with the guard, and {later.Count(treasury => IsShort(treasury.Without))} of them ran out of money without it. "
            + $"The guard left less than no guard in {later.Count(treasury => Money(treasury.With) < Money(treasury.Without))} of the {later.Length}, "
            + $"and less than dollars on day one in {later.Count(treasury => !BeatsDollars(treasury))}.");
    }

    /// <summary>What the first page says of the coins that the settings were chosen on, and of the others.</summary>
    [Fact]
    public void README_says_how_all_coins_did()
    {
        string[][] chosen = [.. Rows("payrolls-125", "guard").Values];
        string[] least = chosen.MinBy(Money)!;
        Assert.DoesNotContain(chosen, IsShort);
        AssertPageSays("README.md", $"all {chosen.Length} treasuries paid every wage. Some had little to spare: one in {least[0]} ended with {Money(least):0} USDT.");

        Treasury[] test = TestTreasuries();
        Treasury[] missed = [.. test.Where(treasury => IsShort(treasury.With))];
        // To miss a wage is to run out of money, but not for two treasuries with dollars on day one: they had coin left, and less than a cent too little cash.
        Assert.All(test, treasury => Assert.Equal(IsShort(treasury.With), Money(treasury.With) < 0m));
        Assert.All(test, treasury => Assert.Equal(IsShort(treasury.Without), Money(treasury.Without) < 0m));
        Assert.DoesNotContain(test, treasury => Money(treasury.Dollars) < 0m);
        AssertPageHasRow("README.md", $"{{0}} in {TestCoins().Length} other coins, opened 2020 to 2025", test, HowManyAreShort);
        Treasury[] rose = [.. test.Where(IsUpByHalf)], fell = [.. test.Where(IsDown)];
        Assert.All(fell, treasury => Assert.True(Money(treasury.Dollars) > Money(treasury.With)));
        AssertPageSays(
            "README.md",
            $"That is at least as safe: the {test.Count(treasury => IsShort(treasury.Dollars))} that missed a wage were short by less than a cent, with coin still in the treasury. "
            + $"In the first test it also left more than the guard in all {fell.Length} treasuries whose coin fell.");
        AssertPageSays("README.md", $"So where the coin rose by half or more, the guard left more in {rose.Count(BeatsDollars)} of {rose.Length}.");
        AssertPageSays(
            "README.md",
            $"At the end of {test.Count(treasury => treasury.With[Array.IndexOf(_header, "open_at_end")] == "yes")} of the {test.Length} guarded treasuries that was too little to sell all the coin, and the rest counts at the last price.");
        Assert.DoesNotContain(missed, treasury => IsShort(treasury.Without));
        AssertPageSays(
            "README.md",
            $"**The guard saved all {test.Count(treasury => IsShort(treasury.Without))} that missed a wage without it, and made {missed.Length} others miss one.** Both held {Assert.Single(missed.Select(treasury => treasury.With[0]).Distinct())},");
    }

    /// <summary>One more setting of the strategy, which was tried after the test.</summary>
    [Fact]
    public void Pages_say_what_a_check_every_hour_does()
    {
        Dictionary<(string Coin, string Opened), string[]> daily = Rows("test-payrolls-125", "guard"), hourly = Rows("test-checks-hourly", "guard");

        Assert.DoesNotContain(hourly.Values, IsShort);
        AssertPageSays(
            "README.md",
            $"With a check every hour (`checkEveryHours: 1`) all {hourly.Count} paid every wage, and the median was {MedianLeft([.. hourly.Values])} instead of {MedianLeft([.. daily.Values])}.");
        AssertPageSays(
            "STUDY.md",
            $"Then all {hourly.Count} treasuries paid every wage. It left less than one check a day in {hourly.Count(run => Money(run.Value) < Money(daily[run.Key]))} of them, and had {MedianOrders(hourly)} orders in a treasury at the median, not {MedianOrders(daily)}.");
    }

    /// <summary>The coins of the test, and what came out for them.</summary>
    [Fact]
    public void STUDY_says_how_the_test_went()
    {
        string[][] sheet = [.. File.ReadLines($"{Folder()}/test-coins.csv").Skip(1).Select(row => row.Split(','))];
        Treasury[] all = TestTreasuries();
        Treasury[] rose = [.. all.Where(IsUpByHalf)], fell = [.. all.Where(IsDown)];

        Assert.Equal(sheet.Select(row => row[0]), TestCoins().Select(coin => $"{coin}USDT"));
        Assert.Equal(sheet.Select(row => row[0]), all.Select(treasury => $"{treasury.With[0]}USDT").Distinct());
        AssertPageSays(
            "STUDY.md",
            $"When the coin rose by half or more, the guard left more than dollars on day one in {rose.Count(BeatsDollars)} of {rose.Length} treasuries. "
            + $"When it fell, the guard left less in {All(fell.Count(treasury => !BeatsDollars(treasury)), fell)}, and {fell.Count(treasury => IsShort(treasury.Without))} of these ran out of money without it.");
        string Fall(Func<IEnumerable<decimal>, decimal> one, Func<Treasury, string[]> way) => Percent(one(all.Select(treasury => DrawdownWithoutWages(way(treasury)))));
        AssertPageSays(
            "STUDY.md",
            $"With the wages not counted as a loss, the median drawdown was {Fall(Middle, treasury => treasury.Without)} without the guard, {Fall(Middle, treasury => treasury.With)} with it and {Fall(Middle, treasury => treasury.Dollars)} with the dollars, "
            + $"and the deepest {Fall(Enumerable.Max, treasury => treasury.Without)}, {Fall(Enumerable.Max, treasury => treasury.With)} and {Fall(Enumerable.Max, treasury => treasury.Dollars)}.");

        AssertStudyCountsTheCutShort(all, sheet);
        AssertPageSays("STUDY.md", $"In {all.Count(IsTooLarge)} of the {all.Length} treasuries the coin that was left at the end, with the guard or without it,");
    }

    /// <summary>The second test, on the years before 2020, next to what its rules had expected.</summary>
    [Fact]
    public void Pages_say_how_the_test_on_2017_to_2019_went()
    {
        string sheet = $"{Folder()}/test-2017-coins.csv";
        Treasury[] all = TreasuriesBefore();
        Treasury[] rose = [.. all.Where(IsUpByHalf)], fell = [.. all.Where(IsDown)], ether = [.. all.Where(treasury => treasury.With[0] == "ETH")];
        Dictionary<(string Coin, string Opened), string[]> daily = Rows("test-2017-payrolls-125", "guard"), hourly = Rows("test-2017-checks-hourly", "guard");
        string Medians(Treasury[] some, params Func<Treasury, string[]>[] ways) => string.Join(" and ", ways.Select(way => MedianLeft([.. some.Select(way)])));

        Assert.Equal(Openings(sheet, "2019-01"), all.Select(treasury => $"{treasury.With[0]},{treasury.Opened}"));
        Assert.DoesNotContain(all, treasury => IsShort(treasury.With) || IsShort(treasury.Dollars) || IsShort(hourly[(treasury.With[0], treasury.Opened)]));
        AssertPageHasRow("README.md", $"{{0}} in {all.Select(treasury => treasury.With[0]).Distinct().Count()} coins, opened 2017 to 2019", all, HowManyAreShort);
        AssertPageSays("STUDY.md", $"Without it {all.Count(treasury => IsShort(treasury.Without))} of the {all.Length} treasuries ran out of money, {ether.Count(treasury => IsShort(treasury.Without))} of the {ether.Length} in ether among them.");
        AssertPageSays(
            "STUDY.md",
            $"**When the coin fell, dollars on day one left more than the guard in {fell.Count(treasury => Money(treasury.Dollars) > Money(treasury.With))} of {fell.Length} treasuries,** as expected: "
            + $"{Medians(fell, treasury => treasury.Dollars)} at the median, against {Medians(fell, treasury => treasury.With)}. {fell.Count(treasury => IsShort(treasury.Without))} of the {fell.Length} ran out of money without a guard.");
        AssertPageSays(
            "STUDY.md",
            $"**When it rose by half or more, the guard left more than the dollars in {rose.Count(BeatsDollars)} of {rose.Length},** as expected, and more than no guard in {rose.Count(treasury => Money(treasury.With) > Money(treasury.Without))}: "
            + $"{Medians(rose, treasury => treasury.With)} at the median, against {Medians(rose, treasury => treasury.Dollars, treasury => treasury.Without)}.");
        AssertPageSays(
            "STUDY.md",
            $"It left more than one check a day in {hourly.Count(run => Money(run.Value) > Money(daily[run.Key]))} treasuries and less in {hourly.Count(run => Money(run.Value) < Money(daily[run.Key]))}, with {MedianOrders(hourly)} orders in a treasury at the median, not {MedianOrders(daily)}.");
        AssertStudyCountsTheCutShort(all, [.. File.ReadLines(sheet).Skip(1).Select(row => row.Split(','))]);
        AssertPageSays("STUDY.md", $"In {all.Count(IsTooLarge)} of the {all.Length} the coin left at the end was too much for the last hour");
    }

    /// <summary>The Engine cannot close the largest treasuries, and they move every average they are in.</summary>
    [Fact]
    public void STUDY_says_how_much_of_the_money_is_in_a_few_treasuries()
    {
        string[][] rows = [.. File.ReadLines($"{Folder()}/tables/payrolls-125.csv").Skip(1).Select(row => row.Split(','))];
        int openAtEnd = Array.IndexOf(_header, "open_at_end");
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
        Assert.Equal(coins, TestCoins());
        AssertPageSays("STUDY.md", $"ranks all {pairs.Length} pairs of that month. The 20 are {string.Join(", ", coins[..^1])} and {coins[^1]}.");
    }

    /// <summary>The test on the years before 2020, by the sheet that was published before the prices were downloaded.</summary>
    [Fact]
    public void STUDY_counts_the_treasuries_of_the_years_before()
    {
        string[] treasuries = Openings($"{Folder()}/test-2017-coins.csv", "2019-01");

        AssertPageSays(
            "STUDY.md",
            $"That makes {treasuries.Select(treasury => treasury.Split(',')[0]).Distinct().Count()} coins and {treasuries.Length} treasuries, {treasuries.Count(treasury => treasury.StartsWith("ETH,", StringComparison.Ordinal))} of them in ether.");
    }

    /// <summary>Added up from the trades, so the count does not rest on the balance the Engine reports.</summary>
    [Fact]
    public void README_counts_the_wages_the_cash_covered() => AssertPageSays(
        "README.md",
        $"Without the guard the treasury paid {Covered("compare/eth-no-guard/result.json")} wages in full, with it {Covered("result.json")}.");

    /// <summary>The same drawdown once more, from the report that the command line of the Engine wrote.</summary>
    [Theory]
    [InlineData("result.json", "payrolls-125", "guard")]
    [InlineData("compare/eth-no-guard/result.json", "payrolls-125", "none")]
    [InlineData("compare/eth-wages-in-dollars/result.json", "eth-wages-in-dollars", "guard")]
    public void The_drawdown_without_wages_follows_from_the_equity_curve(string file, string table, string setting)
    {
        JsonNode result = JsonNode.Parse(File.ReadAllText($"{Folder()}/{file}"))!;
        (long Time, decimal Amount)[] Points(JsonNode? list, string amount) => [.. list!.AsArray().Select(point => (point!["timestamp"]!.GetValue<long>(), point[amount]!.GetValue<decimal>()))];
        (long Time, decimal Amount)[] wages = Points(result["moduleCharges"], "amount");
        decimal[] worth = [.. Points(result["equityCurves"]!["USDT"], "equity").Select(point => point.Amount - wages.Where(wage => wage.Time <= point.Time).Sum(wage => wage.Amount))];
        decimal deepest = Enumerable.Range(0, worth.Length).Max(i => 1m - (worth[i] / worth.Take(i + 1).Append(_treasury).Max()));

        Assert.Equal(Text(deepest * 100m), Text(DrawdownWithoutWages(Rows(table, setting)[("ETH", "2025-10")])));
    }

    /// <summary>The coin was gone before the last payday: the last month with prices is not later than the eleventh after the first.</summary>
    private static void AssertStudyCountsTheCutShort(Treasury[] all, string[][] sheet)
    {
        Dictionary<string, string> last = sheet.Where(row => row[^1].Length > 0).ToDictionary(row => row[0], row => row[^1]);
        Treasury[] cut = [.. all.Where(treasury => last.TryGetValue($"{treasury.With[0]}USDT", out string? to) && string.CompareOrdinal(Later(treasury.Opened, 11), to) > 0)];

        Assert.DoesNotContain(cut, treasury => IsShort(treasury.With));
        AssertPageSays("STUDY.md", $"In {cut.Length} treasuries the coin left Binance before the year was over. None of them missed a wage with the guard, and {cut.Count(treasury => IsShort(treasury.Without))} did without it.");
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

    private static void AssertPageSays(string page, string sentence) => Assert.Contains(sentence, File.ReadAllText($"{Folder()}/{page}"), StringComparison.Ordinal);

    /// <summary>A row with the same figure for each of the four ways: without the guard, with its first sale only, with all of it, and dollars on day one.</summary>
    private static void AssertPageHasRow(string page, string what, Treasury[] treasuries, Func<string[][], string> figure)
    {
        Func<Treasury, string[]>[] ways = [treasury => treasury.Without, treasury => treasury.Once, treasury => treasury.With, treasury => treasury.Dollars];
        Assert.Contains(
            $"| {string.Format(CultureInfo.InvariantCulture, what, treasuries.Length)} | {string.Join(" | ", ways.Select(way => figure([.. treasuries.Select(way)])))} |",
            File.ReadAllLines($"{Folder()}/{page}"));
    }

    private static Treasury[] EtherTreasuries() => Treasuries("payrolls-125", "eth");

    private static Treasury[] TestTreasuries() => Treasuries("test-payrolls-125", "test");

    /// <summary>The treasuries of the second test, on the years before 2020.</summary>
    private static Treasury[] TreasuriesBefore() => Treasuries("test-2017-payrolls-125", "test-2017");

    /// <summary>The treasuries that all four tables have.</summary>
    private static Treasury[] Treasuries(string payrolls, string others)
    {
        Dictionary<(string, string), string[]> without = Rows(payrolls, "none"), with = Rows(payrolls, "guard"), once = Rows($"{others}-sold-once", "guard"), dollars = Rows($"{others}-wages-in-dollars", "guard");
        // Without wages to pay, the treasury grows as its coin does, less the fees.
        return [.. Rows($"{others}-no-wages", "none").Select(alone => new Treasury(alone.Key.Opened, Share(alone.Value), without[alone.Key], once[alone.Key], with[alone.Key], dollars[alone.Key]))];
    }

    private static Dictionary<(string Coin, string Opened), string[]> Rows(string table, string setting) =>
        File.ReadLines($"{Folder()}/tables/{table}.csv").Select(row => row.Split(',')).Where(row => row[2] == setting).ToDictionary(row => (row[0], row[1]));

    private static string[] TestCoins() =>
        [.. File.ReadLines($"{Folder()}/tables/volume-2020-01.csv").Select(row => row.Split(',')).Where(pair => pair[3] == "in the test").Select(pair => pair[1][..^"USDT".Length])];

    private static bool IsUpByHalf(Treasury treasury) => treasury.Growth >= 1.5m;

    private static bool IsUpByLess(Treasury treasury) => treasury.Growth is >= 1m and < 1.5m;

    private static bool IsDown(Treasury treasury) => treasury.Growth < 1m;

    private static bool BeatsDollars(Treasury treasury) => Money(treasury.With) > Money(treasury.Dollars);

    private static string MedianLeft(string[][] rows) => Text(Middle(rows.Select(Share)));

    private static string Percent(decimal value) => string.Create(CultureInfo.InvariantCulture, $"{value:0}%");

    private static decimal Share(string[] row) => Money(row) / _treasury;

    private static decimal DrawdownWithoutWages(string[] row) => Number(row[Array.IndexOf(_header, "drawdown_without_charges_percent")]);

    private static bool IsShort(string[] row) => row[4].Length > 0;

    private static string HowManyAreShort(string[][] rows) => rows.Count(IsShort).ToString(CultureInfo.InvariantCulture);

    /// <summary>With the guard or without it, what was left at the end was more than the Engine could sell in the last hour.</summary>
    private static bool IsTooLarge(Treasury treasury) => new[] { treasury.With, treasury.Without }.Any(row => row[Array.IndexOf(_header, "open_at_end")] == "yes");

    private static string MedianOrders(Dictionary<(string, string), string[]> runs) =>
        Middle(runs.Values.Select(row => Number(row[Array.IndexOf(_header, "orders")]))).ToString("0", CultureInfo.InvariantCulture);

    private static string All(int count, Treasury[] treasuries) => count == treasuries.Length ? $"all {count}" : $"{count} of {treasuries.Length}";

    /// <summary>Money below zero is what was missing for the wages.</summary>
    private static string Shown(string[] row) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Abs(Money(row)):N0}{(Money(row) < 0m ? " short" : "")} ({DrawdownWithoutWages(row):0}%)");

    /// <summary>The folder of the entry: the one with these tables.</summary>
    private static string Folder() => Directory.GetParent(Directory.GetFiles(EntryFiles.Root, "payrolls-125.csv", SearchOption.AllDirectories).Single())!.Parent!.FullName;

    private static string Ratio(decimal money, decimal wages) => (money / wages).ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>The month it was opened in, what one dollar in its coin came to in the same year, and its row for each way to run it.</summary>
    private sealed record Treasury(string Opened, decimal Growth, string[] Without, string[] Once, string[] With, string[] Dollars);
}
