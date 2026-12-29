using Floorkeeper.Tool.Runs;

namespace Floorkeeper.Tests.Tool;

public sealed class TableSummaryTests
{
    [Fact]
    public void Shares_ranks_and_groups_are_worked_out_from_the_rows()
    {
        // Eleven BTC runs end with 100, 200 ... 1100 of 1000 with the guard and with 500 without it, but for a first one that is lost.
        IEnumerable<string> btc = Enumerable.Range(1, 11).SelectMany(i => new[]
        {
            Row("BTC", Month(i), "guard", $"{i}00"),
            i == 1 ? Row("BTC", Month(i), "none", "-50.00", "2022-05-09T10:00:00Z", "2022-05-09T11:00:00Z") : Row("BTC", Month(i), "none", "500"),
        });
        string[] others =
        [
            Row("ETH", "2023-01", "guard", "2000"), Row("ETH", "2023-01", "none", "1000"),
            Row("BNB", "2023-01", "guard", "1000"), Row("BNB", "2023-01", "none", "1000"),
            Row("SOL", "2023-01", "guard", "3000"), Row("SOL", "2023-01", "none", "0", "2023-06-10T04:00:00Z"),
            Row("XRP", "2022-12", "guard", "500"), Row("XRP", "2022-12", "none", "4000"),
        ];

        Assert.Equal(
            [
                "BTC,guard,11,0,0,0.60,0.60,0.20,63.6", "BTC,none,11,1,1,0.45,0.50,0.50,27.3",
                "ETH,guard,1,0,0,2.00,2.00,2.00,100.0", "ETH,none,1,0,0,1.00,1.00,1.00,0.0",
                "BNB,guard,1,0,0,1.00,1.00,1.00,0.0", "BNB,none,1,0,0,1.00,1.00,1.00,0.0",
                "SOL,guard,1,0,0,3.00,3.00,3.00,100.0", "SOL,none,1,1,0,0.00,0.00,0.00,0.0",
                "XRP,guard,1,0,0,0.50,0.50,0.50,0.0", "XRP,none,1,0,0,4.00,4.00,4.00,100.0",
                "BTC ETH BNB SOL,guard,14,0,0,0.90,0.75,0.20,64.3", "BTC ETH BNB SOL,none,14,2,1,0.50,0.50,0.00,21.4",
                "other coins,guard,1,0,0,0.50,0.50,0.50,0.0", "other coins,none,1,0,0,4.00,4.00,4.00,100.0",
                "all coins,guard,15,0,0,0.87,0.70,0.20,60.0", "all coins,none,15,2,1,0.73,0.50,0.00,26.7",
                "BTC since 2023,guard,1,0,0,1.10,1.10,1.10,100.0", "BTC since 2023,none,1,0,0,0.50,0.50,0.50,0.0",
                "ETH since 2023,guard,1,0,0,2.00,2.00,2.00,100.0", "ETH since 2023,none,1,0,0,1.00,1.00,1.00,0.0",
                "BNB since 2023,guard,1,0,0,1.00,1.00,1.00,0.0", "BNB since 2023,none,1,0,0,1.00,1.00,1.00,0.0",
                "SOL since 2023,guard,1,0,0,3.00,3.00,3.00,100.0", "SOL since 2023,none,1,1,0,0.00,0.00,0.00,0.0",
                "BTC ETH BNB SOL since 2023,guard,4,0,0,1.78,1.55,1.00,75.0", "BTC ETH BNB SOL since 2023,none,4,1,0,0.63,0.75,0.00,0.0",
                "all coins since 2023,guard,4,0,0,1.78,1.55,1.00,75.0", "all coins since 2023,none,4,1,0,0.63,0.75,0.00,0.0",
            ],
            TableSummary.Rows([.. btc, .. others], 1_000m));

        // The eleventh month is January 2023.
        static string Month(int i) => i == 11 ? "2023-01" : $"2022-{i + 2:00}";
    }

    [Fact]
    public void The_worst_tenth_of_ten_runs_is_the_worst_one()
    {
        IEnumerable<string> rows = Enumerable.Range(1, 10).SelectMany(i => new[] { Row("BTC", $"2022-{i:00}", "guard", $"{i}00"), Row("BTC", $"2022-{i:00}", "none", "500") });

        Assert.Equal("0.10", TableSummary.Rows(rows, 1_000m)[0].Split(',')[7]);
    }

    [Fact]
    public void A_table_of_some_coins_says_how_many_it_has()
    {
        string[] rows = [Row("BTC", "2022-01", "guard", "1000"), Row("BTC", "2022-01", "none", "900"), Row("XRP", "2022-01", "guard", "1000"), Row("XRP", "2022-01", "none", "900")];

        Assert.Equal(["BTC", "BTC", "XRP", "XRP", "all 2 coins", "all 2 coins"], TableSummary.Rows(rows, 1_000m).Select(row => row.Split(',')[0]));
    }

    [Fact]
    public void A_month_counts_only_when_both_runs_finished()
    {
        string[] rows = [Row("BTC", "2022-01", "guard", "1000"), "BTC,2022-01,none,,,,,,,,,,,,data", Row("BTC", "2022-02", "guard", "800"), Row("BTC", "2022-02", "none", "900")];

        Assert.Equal(["BTC,guard,1,0,0,0.80,0.80,0.80,0.0", "BTC,none,1,0,0,0.90,0.90,0.90,100.0"], TableSummary.Rows(rows, 1_000m));
    }

    private static string Row(string coin, string opened, string setting, string balance, string liquidated = "", string belowZero = "") =>
        $"{coin},{opened},{setting},{liquidated},{belowZero},{balance},2,0,0,0,0.00,0.00,1.00,,";
}
