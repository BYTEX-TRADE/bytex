using System.Globalization;
using System.Text.Json.Nodes;
using Floorkeeper.Strategies.Loan;
using Floorkeeper.Tests.Entry;
using Floorkeeper.Tool.Runs;

namespace Floorkeeper.Tests.Loan;

public sealed class LoanEntryTests
{
    /// <summary>Your own money at the start of every loan.</summary>
    private const decimal _own = 10_000m;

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

    /// <summary>The second table: all Bitcoin loans, by what bitcoin did in the year of the loan.</summary>
    [Fact]
    public void README_shows_all_bitcoin_loans()
    {
        (string[] Without, string[] With, string[] NoLoan)[] loans = AllBitcoinLoans();
        string[] page = File.ReadAllLines($"{Folder()}/README.md");
        void Row(string what, Func<string[][], string> figure) => Assert.Contains(
            $"| {what} | {figure([.. loans.Select(loan => loan.Without)])} | {figure([.. loans.Select(loan => loan.With)])} | {figure([.. loans.Select(loan => loan.NoLoan)])} |",
            page);
        void Median(string what, Func<decimal, bool> rose) => Row(
            string.Format(CultureInfo.InvariantCulture, what, loans.Count(loan => rose(Growth(loan.NoLoan)))),
            way => Text(Middle(way.Where((_, index) => rose(Growth(loans[index].NoLoan))).Select(Growth))));

        Row("Sold by the lender", way => way.Count(row => row[3].Length > 0).ToString(CultureInfo.InvariantCulture));
        Median("Median when bitcoin rose by half or more ({0} loans)", growth => growth >= 1.5m);
        Median("Median when it rose by less ({0} loans)", growth => growth is >= 1m and < 1.5m);
        Median("Median when it fell ({0} loans)", growth => growth < 1m);
        Median("Median of all {0}", _ => true);
        Row("Mean", way => Text(way.Average(Growth)));
        Row("The worst tenth left at most", way => Text(way.Select(Growth).Order().ElementAt((way.Length - 1) / 10)));
        Row("The worst loan left", way => Text(way.Min(Growth)));
        Row("Maximum drawdown, median (deepest)", way => string.Create(CultureInfo.InvariantCulture, $"{Middle(way.Select(Drawdown)):0.0}% ({way.Max(Drawdown):0.0}%)"));
    }

    /// <summary>What the medians do not say: in how many loans one way left more money than another.</summary>
    [Fact]
    public void README_counts_the_bitcoin_loans()
    {
        (string[] Without, string[] With, string[] NoLoan)[] loans = AllBitcoinLoans();
        ILookup<bool, (string[] Without, string[] With, string[] NoLoan)> rose = loans.ToLookup(loan => Growth(loan.NoLoan) >= 1.5m);
        (string[] Without, string[] With, string[] NoLoan)[] fell = [.. loans.Where(loan => Growth(loan.NoLoan) < 1m)];

        Assert.All(rose[false], loan => Assert.True(Growth(loan.NoLoan) > Growth(loan.With), loan.With[1]));
        Assert.All(loans, loan => Assert.True(Drawdown(loan.NoLoan) < Drawdown(loan.With), loan.With[1]));
        AssertReadmeSays(
            $"When bitcoin rose by half or more, the guarded loan left more than selling half of the coin in {rose[true].Count(loan => Growth(loan.With) > Growth(loan.NoLoan))} of {rose[true].Count()} loans, "
            + $"and less than the loan without the guard in {rose[true].Count(loan => Growth(loan.With) < Growth(loan.Without))}. "
            + $"When it fell, it left more than the loan without the guard in {fell.Count(loan => Growth(loan.With) > Growth(loan.Without))} of {fell.Length}. "
            + $"Selling half left more than the guarded loan in all {rose[false].Count()} loans without such a rise, and had the smaller drawdown in all {loans.Length}.");
    }

    /// <summary>A guard set from the prices up to 2022, on the loans opened after them.</summary>
    [Fact]
    public void README_says_how_a_guard_set_from_older_prices_did()
    {
        ILookup<string, string[]> loans = Rows("btc-worst-drop-40", "BTC,").Where(row => string.CompareOrdinal(row[1], "2023") > 0).ToLookup(row => row[2]);
        string[] sold = [.. loans["none"].Select(row => row[3]).Where(time => time.Length > 0)];
        int poorer = loans["guard"].Zip(loans["none"]).Count(pair => pair.First[1] == pair.Second[1] && Money(pair.First) < Money(pair.Second));

        Assert.All(loans["guard"], row => Assert.Empty(row[3]));
        AssertReadmeSays(
            $"a guard set for 40% instead of 50% keeps all {loans["guard"].Count()} loans opened since 2023 from being sold. "
            + $"Without a guard {sold.Length} were sold, {sold.Count(time => time.StartsWith("2026-02-0", StringComparison.Ordinal))} of them in the first week of February 2026. "
            + $"That guard also left {poorer} of the {loans["guard"].Count()} with less money than no guard did.");
    }

    /// <summary>The page is about Bitcoin and says in one sentence how the other coins did.</summary>
    [Fact]
    public void README_says_how_all_coins_did()
    {
        string[] with = Rows("loans-summary", "all coins,guard,").Single(), without = Rows("loans-summary", "all coins,none,").Single();
        string[][] sold = [.. Rows("loans", "").Where(row => row[2] == "guard" && row[3].Length > 0)];
        int fell = sold.Count(row => row[3].StartsWith("2025-10-10", StringComparison.Ordinal));
        string[] worst = sold.MinBy(Money)!;

        Assert.Equal(("ETH", "2020-02"), (worst[0], worst[1]));
        AssertReadmeSays(string.Create(
            CultureInfo.InvariantCulture,
            $"Of {with[2]} loans on [ten coins](STUDY.md), {without[3]} were liquidated without the guard and {with[3]} with it, and {with[4]} ended below zero with it instead of {without[4]}: the coin no longer covered the loan. The worst, on Ethereum, left a debt of {-Money(worst):N0} USDT."));
        AssertReadmeSays($"Falls ended {fell} of the {with[2]} guarded loans, spikes {sold.Length - fell}");
    }

    private static void AssertReadmeSays(string sentence) => Assert.Contains(sentence, File.ReadAllText($"{Folder()}/README.md"), StringComparison.Ordinal);

    /// <summary>The loan of every month without the guard, with it, and with half of the coin sold instead. The last one grows as bitcoin does, less the fees.</summary>
    private static (string[] Without, string[] With, string[] NoLoan)[] AllBitcoinLoans()
    {
        (string[] Without, string[] With, string[] NoLoan)[] loans = [.. Bitcoin("loans", "none").Zip(Bitcoin("loans", "guard"), Bitcoin("no-loan", "none"))];
        Assert.All(loans, loan => Assert.Equal((loan.With[1], loan.With[1]), (loan.Without[1], loan.NoLoan[1])));
        return loans;
    }

    private static string[][] Bitcoin(string table, string setting) => [.. Rows(table, "BTC,").Where(row => row[2] == setting)];

    /// <summary>What was left of your own money, as a multiple of it.</summary>
    private static decimal Growth(string[] row) => Money(row) / _own;

    private static decimal Middle(IEnumerable<decimal> values) => values.Order().ToArray() is { Length: var count } sorted && count % 2 == 1
        ? sorted[count / 2]
        : throw new InvalidOperationException("Two values are in the middle.");

    private static string Text(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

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
