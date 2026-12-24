using System.Globalization;
using System.Text.Json.Nodes;
using Floorkeeper.Strategies.Loan;
using Floorkeeper.Tests.Entry;
using Floorkeeper.Tool.Runs;

namespace Floorkeeper.Tests.Loan;

public sealed class LoanEntryTests
{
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
    [InlineData("Solana, 1 November 2022", "compare/sol-2022-no-guard", "compare/sol-2022", "SOL,2022-11")]
    [InlineData("Bitcoin, 1 December 2020", "compare/btc-2020-no-guard", "compare/btc-2020", "BTC,2020-12")]
    public void README_opens_with_what_the_runs_came_to(string loan, string without, string with, string month)
    {
        string[] noLoan = Rows("no-loan", $"{month},none,").Single();

        Assert.Contains(
            $"| {loan} | {Outcome(without)} | {Outcome(with)} | {Shown(Money(noLoan), Drawdown(noLoan))} |",
            File.ReadLines($"{Folder()}/README.md"));
    }

    /// <summary>The second table: every Bitcoin loan without the guard, with it, and with half of the coin sold instead.</summary>
    [Theory]
    [InlineData("Without the guard", "loans", "none")]
    [InlineData("With the guard", "loans", "guard")]
    [InlineData("No loan, half the coin sold", "no-loan", "none")]
    public void README_shows_all_bitcoin_loans_next_to_no_loan(string what, string table, string setting)
    {
        string[] group = Rows($"{table}-summary", $"BTC,{setting},").Single();
        string[][] loans = Bitcoin(table, setting);
        string drawdown = loans.Select(Drawdown).Order().ElementAt(loans.Length / 2).ToString("0.0", CultureInfo.InvariantCulture);

        Assert.Equal(["71", "0"], [group[2], group[4]]);
        Assert.Contains($"| {what} | {group[3]} | {group[5]} | {group[6]} | {group[7]} | {drawdown}% |", File.ReadLines($"{Folder()}/README.md"));
    }

    /// <summary>What no summary holds: in how many loans one way left more money than another.</summary>
    [Fact]
    public void README_counts_the_bitcoin_loans()
    {
        (decimal With, decimal Without, decimal NoLoan, bool Sold)[] loans =
        [
            .. Bitcoin("loans", "guard").Zip(Bitcoin("loans", "none"), Bitcoin("no-loan", "none")).Select(loan =>
            {
                Assert.Equal((loan.First[1], loan.First[1]), (loan.Second[1], loan.Third[1]));
                return (Money(loan.First), Money(loan.Second), Money(loan.Third), loan.Second[3].Length > 0);
            }),
        ];
        (decimal With, decimal Without, decimal NoLoan, bool Sold)[] sold = [.. loans.Where(loan => loan.Sold)], kept = [.. loans.Where(loan => !loan.Sold)];
        string text = File.ReadAllText($"{Folder()}/README.md");

        Assert.Contains(
            $"Of the {sold.Length} loans that the lender sold, the guard left more money in {sold.Count(loan => loan.With > loan.Without)}. Of the other {kept.Length} it left more in {kept.Count(loan => loan.With > loan.Without)}.",
            text,
            StringComparison.Ordinal);
        Assert.Contains(
            $"Selling half of the coin left more than the guarded loan in {loans.Count(loan => loan.NoLoan > loan.With)} of the {loans.Length}, and in {sold.Count(loan => loan.NoLoan > loan.With)} of those {sold.Length}.",
            text,
            StringComparison.Ordinal);
    }

    /// <summary>The page is about Bitcoin and says in one sentence how the other coins did.</summary>
    [Fact]
    public void README_says_how_all_coins_did()
    {
        string[] with = Rows("loans-summary", "all coins,guard,").Single(), without = Rows("loans-summary", "all coins,none,").Single();

        Assert.Contains(
            $"Of {with[2]} loans on ten coins, {without[3]} were liquidated without the guard and {with[3]} with it, and {with[4]} ended below zero with it instead of {without[4]}",
            File.ReadAllText($"{Folder()}/README.md"),
            StringComparison.Ordinal);
    }

    private static string[][] Bitcoin(string table, string setting) => [.. Rows(table, "BTC,").Where(row => row[2] == setting)];

    private static IEnumerable<string[]> Rows(string table, string start) =>
        File.ReadLines($"{Folder()}/tables/{table}.csv").Where(row => row.StartsWith(start, StringComparison.Ordinal)).Select(row => row.Split(','));

    private static decimal Money(string[] row) => Number(row[Array.IndexOf(RunTable.Header.Split(','), "ending_balance")]);

    private static decimal Drawdown(string[] row) => Number(row[Array.IndexOf(RunTable.Header.Split(','), "max_drawdown_percent")]);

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

    private static decimal Number(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);
}
