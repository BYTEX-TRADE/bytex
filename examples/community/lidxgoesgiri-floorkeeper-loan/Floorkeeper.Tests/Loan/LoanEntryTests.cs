using System.Globalization;
using System.Text.Json.Nodes;
using Floorkeeper.Strategies.Loan;
using Floorkeeper.Tests.Entry;
using Floorkeeper.Tool.Runs;
using static Floorkeeper.Tests.Entry.RunRows;

namespace Floorkeeper.Tests.Loan;

public sealed class LoanEntryTests
{
    /// <summary>Your own money at the start of every loan.</summary>
    private const decimal _own = 10_000m;

    private static readonly string[] _header = RunTable.Header(isCash: false).Split(',');

    /// <summary>The config states the interest as an amount, so nothing but this ties it to 6% a year on the opening debt.</summary>
    [Fact]
    public void Interest_matches_openings()
    {
        JsonNode[] venues = Venues();

        Assert.Equal(6, venues.Length);
        Assert.All(venues, venue =>
        {
            decimal own = Number(venue["startingBalances"]![0]!.GetValue<string>().Split(' ')[0]);
            decimal ltv = venue.Root["strategies"]![0]!["payload"]!["openingLtv"]!.GetValue<decimal>();
            decimal monthly = Number(venue["modules"]![0]!["parameters"]!["amount"]!.GetValue<string>());
            Assert.Equal(own * ltv / (1m - ltv) * 0.06m / 12m, monthly);
        });
    }

    /// <summary>The page names one leverage for all runs. It decides how much free margin a larger short needs.</summary>
    [Fact]
    public void Every_run_has_the_leverage_of_the_page() => Assert.All(Venues(), venue => Assert.Equal(10, venue["defaultLeverage"]!.GetValue<int>()));

    /// <summary>The first table: the money left and, in brackets, the maximum drawdown, for the loan without the guard, with it, and for no loan.</summary>
    [Theory]
    [InlineData("Bitcoin, 1 October 2025", "compare/btc-no-guard", ".", "BTC,2025-10")]
    [InlineData("Bitcoin, 1 December 2020", "compare/btc-2020-no-guard", "compare/btc-2020", "BTC,2020-12")]
    public void README_opens_with_what_the_runs_came_to(string loan, string without, string with, string month)
    {
        string[] noLoan = Rows("no-loan", $"{month},none,").Single();

        Assert.Contains(
            $"| {loan} | {Outcome(without)} | {Outcome(with)} | {Shown(Money(noLoan), Drawdown(noLoan))} |",
            File.ReadLines($"{Folder()}/README.md"));
    }

    /// <summary>All Bitcoin loans, by what bitcoin did in the year of the loan: those the settings were chosen on, and those of the test.</summary>
    [Theory]
    [InlineData("README.md", "", "")]
    [InlineData("STUDY.md", "test-2017-", " of the test")]
    public void Pages_show_all_bitcoin_loans(string page, string test, string years)
    {
        string[] lines = File.ReadAllLines($"{Folder()}/{page}");
        Loan[] all = BitcoinLoans(test);
        void Row(string what, Func<Loan, bool> isCounted, Func<string[][], string> figure)
        {
            Loan[] loans = [.. all.Where(isCounted)];
            Assert.Contains(
                $"| {string.Format(CultureInfo.InvariantCulture, what, loans.Length)} | {figure([.. loans.Select(loan => loan.Without)])} | {figure([.. loans.Select(loan => loan.With)])} | {figure([.. loans.Select(loan => loan.SellsCoin)])} | {figure([.. loans.Select(loan => loan.NoLoan)])} |",
                lines);
        }

        static string Median(string[][] way) => Text(Middle(way.Select(Growth)));

        Assert.Contains($"| {all.Length} Bitcoin loans{years} | Without the guard | With the guard | A guard that sells coin | No loan, half the coin sold |", lines);
        Row("Sold by the lender", _ => true, way => way.Count(IsSold).ToString(CultureInfo.InvariantCulture));
        Row("Median when bitcoin rose by half or more ({0} loans)", IsUpByHalf, Median);
        Row("Median when it rose by less ({0} loans)", loan => !IsUpByHalf(loan) && !IsDown(loan), Median);
        Row("Median when it fell ({0} loans)", IsDown, Median);
        Row("Median of all {0}", _ => true, Median);
        Row("The worst loan left", _ => true, way => Text(way.Min(Growth)));
        Row("Maximum drawdown, median (deepest)", _ => true, Drawdowns);
    }

    /// <summary>What the medians do not say: in how many loans one way left more money than another.</summary>
    [Fact]
    public void Pages_count_the_bitcoin_loans()
    {
        Loan[] loans = BitcoinLoans(), test = BitcoinLoans("test-2017-");
        Loan[] rose = [.. loans.Where(IsUpByHalf)], others = [.. loans.Where(loan => !IsUpByHalf(loan))], fell = [.. loans.Where(IsDown)];

        Assert.All(others, loan => Assert.True(Money(loan.NoLoan) > Money(loan.With), loan.With[1]));
        Assert.All(test, loan => Assert.True(Money(loan.NoLoan) > Money(loan.With), loan.With[1]));
        Assert.All(loans, loan => Assert.True(Drawdown(loan.NoLoan) < Drawdown(loan.With), loan.With[1]));
        AssertPageSays(
            "README.md",
            $"With such a rise the guarded loan left more than selling half of the coin did in {rose.Count(loan => Money(loan.With) > Money(loan.NoLoan))} of {rose.Length} loans from 2020 to 2025, but in none of the {test.Count(IsUpByHalf)} in the test. "
            + $"Without such a rise selling half left more every time: in all {others.Length} loans, and in all {test.Count(loan => !IsUpByHalf(loan))} of the test.");
        AssertPageSays(
            "STUDY.md",
            $"When bitcoin rose by half or more, the guarded loan left more than that in {rose.Count(loan => Money(loan.With) > Money(loan.NoLoan))} of {rose.Length} loans, "
            + $"and less than the loan without the guard in {rose.Count(loan => Money(loan.With) < Money(loan.Without))}. "
            + $"When it fell, it left more than the loan without the guard in {fell.Count(loan => Money(loan.With) > Money(loan.Without))} of {fell.Length}. "
            + $"Selling half left more than the guarded loan in all {others.Length} loans without such a rise, and had the smaller drawdown in all {loans.Length}.");

        static bool BeatsSellingCoin(Loan loan) => Money(loan.With) > Money(loan.SellsCoin);
        Assert.All(fell, loan => Assert.True(BeatsSellingCoin(loan), loan.With[1]));
        Assert.All(fell, loan => Assert.Equal("0", loan.With[Array.IndexOf(_header, "coin_sales")]));
        AssertPageSays(
            "README.md",
            $"From 2020 to 2025 it did so in all {fell.Length} loans in which bitcoin fell, and in {loans.Count(BeatsSellingCoin)} of all {loans.Length}. "
            + $"In the test it did so in {test.Where(IsDown).Count(BeatsSellingCoin)} of {test.Count(IsDown)}, and in {test.Count(BeatsSellingCoin)} of all {test.Length}.");
        AssertPageSays(
            "STUDY.md",
            $"In the {fell.Length} loans in which bitcoin fell, the short left more every time and no coin was sold. In the other {loans.Length - fell.Length} it left more in {loans.Except(fell).Count(BeatsSellingCoin)}.");
    }

    /// <summary>What came out of the test on the years before 2020, next to what its rules had expected.</summary>
    [Fact]
    public void Pages_say_how_the_test_went()
    {
        Dictionary<(string Coin, string Opened), string[]> With(string table, string setting) => Rows(table, "").Where(row => row[2] == setting).ToDictionary(row => (row[0], row[1]));
        Dictionary<(string Coin, string Opened), string[]> with = With("test-2017-loans", "guard"), without = With("test-2017-loans", "none"), noLoan = With("test-2017-no-loan", "none");
        string[][] lost = [.. with.Values.Where(IsSold)];
        Loan[] bitcoin = BitcoinLoans("test-2017-");
        Loan[] rose = [.. bitcoin.Where(IsUpByHalf)], fell = [.. bitcoin.Where(IsDown)];

        Assert.Equal(Openings($"{Folder()}/test-2017-coins.csv", "2019-01"), with.Keys.Select(loan => $"{loan.Coin},{loan.Opened}"));
        Assert.Equal(with.Keys, without.Keys);
        Assert.Equal(with.Keys, noLoan.Keys);
        Assert.DoesNotContain(bitcoin, loan => IsSold(loan.With) || Money(loan.With) >= Money(loan.NoLoan));
        AssertPageSays(
            "README.md",
            $"**The lender sold none of the guarded Bitcoin loans.** Without the guard it sold {BitcoinLoans().Count(loan => IsSold(loan.Without))} of the {BitcoinLoans().Length} opened from 2020 to 2025, "
            + $"and {bitcoin.Count(loan => IsSold(loan.Without))} of the {bitcoin.Length} in [a test on 2017 to 2019](STUDY.md#a-test-on-2017-to-2019).");
        AssertPageSays("README.md", $"But when bitcoin fell, the guard left more than no guard in only {fell.Count(loan => Money(loan.With) > Money(loan.Without))} of {fell.Length} loans.");
        int Others(Dictionary<(string Coin, string Opened), string[]> loans, Func<string[], bool> isCounted) => loans.Count(loan => loan.Key.Coin != "BTC" && isCounted(loan.Value));
        AssertPageSays(
            "STUDY.md",
            $"**In the {with.Keys.Select(loan => loan.Coin).Distinct().Count() - 1} other coins {Others(with, IsSold)} of {Others(with, _ => true)} guarded loans were liquidated, against {Others(without, IsSold)} without the guard.**");

        AssertPageSays(
            "STUDY.md",
            $"Without it {bitcoin.Count(loan => IsSold(loan.Without))} of the {bitcoin.Length} were, "
            + $"{bitcoin.Count(loan => string.CompareOrdinal(loan.Without[3], "2018-11-19") > 0 && string.CompareOrdinal(loan.Without[3], "2018-11-25") < 0)} of them between 19 and 24 November 2018.");
        AssertPageSays("STUDY.md", $"**When bitcoin fell, the guard left more than no guard in {fell.Count(loan => Money(loan.With) > Money(loan.Without))} of {fell.Length} loans. The rules expected that in nearly all.**");
        Loan[] poorer = [.. fell.Where(loan => Money(loan.With) < Money(loan.Without))];
        Assert.False(IsSold(poorer[0].Without));
        AssertPageSays(
            "STUDY.md",
            $"The loan from {Month(poorer[0])} stayed open without the guard as well, and there the short only cost money. "
            + $"The one from {Month(poorer[1])} was sold on {SoldOn(poorer[1])} without the guard, and left {Text(Growth(poorer[1].Without))}. "
            + $"With the guard it stayed open for the rest of the fall, and left {Text(Growth(poorer[1].With))}.");
        AssertPageSays("STUDY.md", $"Next to selling coin the guard was ahead in {fell.Count(loan => Money(loan.With) > Money(loan.SellsCoin))} of the {fell.Length}.");
        Loan richer = rose.Single(loan => Money(loan.With) >= Money(loan.Without));
        AssertPageSays(
            "STUDY.md",
            $"**When bitcoin rose by half or more, the guard left less than no guard in {rose.Length - 1} of {rose.Length},** as expected. The fourth, from {Month(richer)}, was liquidated without the guard on {SoldOn(richer)}.");
        Assert.Equal(["ETH 2018-06", "BNB 2018-08", "LTC 2018-06"], lost.Select(row => $"{row[0]} {row[1]}"));
        Assert.All(lost, row => Assert.Empty(row[4]));
        AssertPageSays("STUDY.md", $"None of the three ended below zero: they left {Text(Growth(lost[0]))}, {Text(Growth(lost[1]))} and {Text(Growth(lost[2]))}.");
        AssertPageSays("STUDY.md", $"**Selling half of the coin instead of borrowing left more** than the guarded loan in all {bitcoin.Length} Bitcoin loans, the {rose.Length} in which bitcoin rose by half or more among them, and in {with.Count(loan => Money(noLoan[loan.Key]) > Money(loan.Value))} of all {with.Count}.");
        AssertPageSays("STUDY.md", $"{with.Values.Count(row => row[Array.IndexOf(_header, "open_at_end")] == "yes")} guarded loans were too large to be sold");
    }

    /// <summary>A guard set from the prices up to 2022, on the loans opened after them.</summary>
    [Fact]
    public void STUDY_says_how_a_guard_set_from_older_prices_did()
    {
        ILookup<string, string[]> loans = Rows("btc-worst-drop-40", "BTC,").Where(row => string.CompareOrdinal(row[1], "2023") > 0).ToLookup(row => row[2]);
        int poorer = loans["guard"].Zip(loans["none"]).Count(pair => pair.First[1] == pair.Second[1] && Money(pair.First) < Money(pair.Second));

        AssertPageSays("STUDY.md", $"is that guard on the {loans["guard"].Count()} loans opened later. It left {poorer} of them with less money than no guard did.");
    }

    /// <summary>The page is about Bitcoin and says in one sentence how the other coins did.</summary>
    [Fact]
    public void Pages_say_how_all_coins_did()
    {
        string[] with = Rows("loans-summary", "all coins,guard,").Single(), without = Rows("loans-summary", "all coins,none,").Single();
        string[][] sold = [.. Rows("loans", "").Where(row => row[2] == "guard" && row[3].Length > 0)];
        string[] crashed = [.. sold.Where(row => row[3].StartsWith("2025-10-10", StringComparison.Ordinal)).Select(row => row[0])];
        int fell = crashed.Length;
        string[] worst = sold.MinBy(Money)!;

        Assert.Equal(("ETH", "2020-02"), (worst[0], worst[1]));
        AssertPageSays("STUDY.md", string.Create(CultureInfo.InvariantCulture, $"Ethereum from February 2020 ended {-Money(worst):N0} USDT below zero"));
        AssertPageSays(
            "README.md",
            $"Of {with[2]} loans on [ten coins](STUDY.md#where-it-fails), {without[3]} were liquidated without the guard and {with[3]} with it, and {with[4]} ended below zero with it instead of {without[4]}: the coin no longer covered the loan. "
            + $"{fell} of the {with[3]} went in one hour on 10 October 2025, when six coins fell by 53% to 68% between two checks.");
        // The prices are not in this folder: the number of coins is counted, the size of the falls only has to be the same on both pages.
        Assert.Equal(6, crashed.Distinct().Count());
        AssertPageSays("STUDY.md", "fell by 53% to 68% from the last check");
        AssertPageSays("README.md", $"Falls ended {fell} of the {with[2]} guarded loans, spikes {sold.Length - fell}");
        string[] sells = Rows("sell-coin-summary", "all coins,guard,").Single();
        AssertPageSays("STUDY.md", $"**A guard that sells coin does better there:** {sells[3]} of the {sells[2]} were liquidated with it, and {sells[4]} ended below zero.");
        Loan[] bitcoin = BitcoinLoans();
        Assert.DoesNotContain(bitcoin, loan => IsSold(loan.With) || IsSold(loan.SellsCoin));
        AssertPageSays(
            "README.md",
            $"A guard that sells coin does better there: {sells[3]} were liquidated with it, and {sells[4]} ended below zero. "
            + $"In bitcoin neither lost a loan, and the worst one left {Text(bitcoin.Min(loan => Growth(loan.With)))} with the short, against {Text(bitcoin.Min(loan => Growth(loan.SellsCoin)))}.");
    }

    /// <summary>The test on the years before 2020, by the sheet that was published before the prices were downloaded.</summary>
    [Fact]
    public void STUDY_counts_the_loans_of_the_years_before()
    {
        string[] loans = Openings($"{Folder()}/test-2017-coins.csv", "2019-01");

        AssertPageSays("STUDY.md", $"That makes {loans.Length} loans, {loans.Count(loan => loan.StartsWith("BTC,", StringComparison.Ordinal))} of them in Bitcoin.");
    }

    private static void AssertPageSays(string page, string sentence) => Assert.Contains(sentence, File.ReadAllText($"{Folder()}/{page}"), StringComparison.Ordinal);

    /// <summary>The loan of every month, in each of the four ways.</summary>
    private static Loan[] BitcoinLoans(string test = "")
    {
        string[][] without = Bitcoin($"{test}loans", "none"), with = Bitcoin($"{test}loans", "guard"), sells = Bitcoin($"{test}sell-coin", "guard"), noLoan = Bitcoin($"{test}no-loan", "none");
        Assert.All<string[][]>([without, sells, noLoan], way => Assert.Equal(with.Select(row => row[1]), way.Select(row => row[1])));
        return [.. with.Select((row, index) => new Loan(without[index], row, sells[index], noLoan[index]))];
    }

    private static bool IsUpByHalf(Loan loan) => Growth(loan.NoLoan) >= 1.5m;

    private static bool IsDown(Loan loan) => Growth(loan.NoLoan) < 1m;

    private static bool IsSold(string[] row) => row[3].Length > 0;

    private static string Month(Loan loan) => DateOnly.ParseExact(loan.With[1], "yyyy-MM", CultureInfo.InvariantCulture).ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>The day on which the lender sold the loan without the guard.</summary>
    private static string SoldOn(Loan loan) => DateOnly.ParseExact(loan.Without[3][..10], "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

    private static string[][] Bitcoin(string table, string setting) => [.. Rows(table, "BTC,").Where(row => row[2] == setting)];

    /// <summary>What was left of your own money, as a multiple of it.</summary>
    private static decimal Growth(string[] row) => Money(row) / _own;

    private static IEnumerable<string[]> Rows(string table, string start) =>
        File.ReadLines($"{Folder()}/tables/{table}.csv").Where(row => row.StartsWith(start, StringComparison.Ordinal)).Select(row => row.Split(','));

    private static string Outcome(string run)
    {
        JsonNode result = JsonNode.Parse(File.ReadAllText($"{Folder()}/{run}/result.json"))!;
        JsonNode money = result["currencies"]![0]!;
        string shown = Shown(money["endingBalance"]!.GetValue<decimal>(), money["maxDrawdownPercent"]!.GetValue<decimal>());
        return result["liquidations"]!.AsArray() is [{ } sale, ..]
            ? string.Create(CultureInfo.InvariantCulture, $"{shown}, sold by the lender on {DateTime.UnixEpoch.AddTicks(sale["timestamp"]!.GetValue<long>() / 100):d MMMM yyyy}")
            : shown;
    }

    private static string Shown(decimal left, decimal drawdownPercent) => string.Create(CultureInfo.InvariantCulture, $"{left:N0} ({drawdownPercent:0}%)");

    private static JsonNode[] Venues() =>
        [.. EntryFiles.Configs().Where(json => json.Contains(typeof(LoanGuard).FullName!, StringComparison.Ordinal)).Select(json => JsonNode.Parse(json)!["venues"]![0]!)];

    /// <summary>The folder of the entry: the one with these tables.</summary>
    private static string Folder() => Directory.GetParent(Directory.GetFiles(EntryFiles.Root, "loans.csv", SearchOption.AllDirectories).Single())!.Parent!.FullName;

    /// <summary>One month, and its row for each way to get the money. The last one grows as bitcoin does, less the fees.</summary>
    private sealed record Loan(string[] Without, string[] With, string[] SellsCoin, string[] NoLoan);
}
