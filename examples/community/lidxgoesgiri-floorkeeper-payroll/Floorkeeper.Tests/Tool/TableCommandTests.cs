using System.Globalization;
using Floorkeeper.Tool;

namespace Floorkeeper.Tests.Tool;

/// <summary>
/// The <c>table</c> command on two made-up months. The price is 100, and 40 from 10 November 05:00 on. Every figure below was worked
/// out by hand: 0.1% of a coin trade and 0.05% of a perpetual trade go to the venue, and a month costs 10.
/// </summary>
public sealed class TableCommandTests : IAsyncLifetime
{
    private const string _header = "coin,opened,setting,liquidated_at,below_zero_at,ending_balance,orders,short_cuts,coin_sales,refused,funding,charges,max_drawdown_percent,open_at_end,failure\n";

    private readonly SyntheticMarket _market = new()
    {
        ArchiveName = "table-BTCUSDT",
        // The one of 1 November belongs to no loan: the first has ended by then and the second has not begun.
        Funding = [("2025-10-10T08:00:00Z", 0.001m), ("2025-11-01T00:00:00Z", 0.5m), ("2025-11-05T08:00:00Z", -0.002m)],
    };

    private string Out => $"{_market.Root}/tables/loans.csv";

    private string Summary => $"{_market.Root}/tables/loans-summary.csv";

    public async Task InitializeAsync()
    {
        await _market.WriteAsync("2025-10-01T01:00:00Z", [.. Enumerable.Repeat(100m, (31 + 9) * 24 + 4), .. Enumerable.Repeat(40m, (20 * 24) + 20)]);
        await File.WriteAllTextAsync($"{_market.Root}/instruments.csv", """
            symbol,market,from,priceStep,sizeStep,marginInit,marginMaint,makerFee,takerFee
            BTCUSDT,spot,2025-10,0.01,0.00001,0.01,0.20,0.001,0.001
            BTCUSDT,perp,2025-10,0.01,0.001,0.01,0.01,0.0002,0.0005
            """);
        await File.WriteAllTextAsync($"{_market.Root}/backtest.json", $$"""
            {
              "engine": { "runId": "table-test" },
              "venues": [
                {
                  "venue": "BINANCE", "omsType": "netting", "accountType": "margin",
                  "startingBalances": ["1000 USDT"], "defaultLeverage": 100, "barExecution": "ohlcPath", "barVolumeShare": 0.10,
                  "modules": [ { "name": "floorkeeper.monthlyCharge", "parameters": { "amount": "10", "currency": "USDT", "months": "1", "onlyWhileOpen": "true", "label": "interest" } } ]
                }
              ],
              "data": [
                { "catalogPath": "{{_market.Root}}/BTCUSDT-2025-10", "dataKind": "bars", "candleSeries": "{{SyntheticMarket.PerpBars}}" },
                { "catalogPath": "{{_market.Root}}/BTCUSDT-2025-10", "dataKind": "bars", "candleSeries": "{{SyntheticMarket.SpotBars}}" },
                { "catalogPath": "{{_market.Root}}/BTCUSDT-2025-10", "dataKind": "funding", "marketKey": "bx-market:v2/BINANCE/BTCUSDT-PERP" }
              ],
              "strategies": [
                { "providerId": "bytex.importable", "name": "Floorkeeper.Tests.Tool.ScriptedStrategy", "payload": { "strategyId": "Scripted-001", "guard": true, "size": 20 } }
              ],
              "start": "2025-10-01T01:00:00Z",
              "end": "2025-11-01T00:00:00Z",
              "closePositionsAtEnd": true
            }
            """);
    }

    public Task DisposeAsync()
    {
        _market.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Table_counts_every_run()
    {
        Assert.Equal((0, ""), await TableAsync("--to", "2025-11"));

        Assert.Equal(
            _header +
            """
            BTC,2025-10,guard,,,985.90,6,1,1,0,0.90,-10.00,1.41,,
            BTC,2025-10,none,,,986.00,2,0,0,0,0.00,-10.00,1.40,,
            BTC,2025-11,guard,,,384.61,6,1,1,0,-1.80,-10.00,61.54,,
            BTC,2025-11,none,2025-11-10T05:00:00Z,2025-11-10T05:00:00Z,-202.80,2,0,0,0,0.00,0.00,120.28,,

            """.ReplaceLineEndings("\n"),
            await File.ReadAllTextAsync(Out));
        Assert.Equal(
            """
            group,setting,runs,liquidated,below_zero,mean,median,worst_tenth,better_off_percent
            BTC,guard,2,0,0,0.69,0.69,0.38,50.0
            BTC,none,2,1,1,0.39,0.39,-0.20,50.0
            BTC since 2023,guard,2,0,0,0.69,0.69,0.38,50.0
            BTC since 2023,none,2,1,1,0.39,0.39,-0.20,50.0

            """.ReplaceLineEndings("\n"),
            await File.ReadAllTextAsync(Summary));
    }

    [Fact]
    public async Task Csv_is_the_same_under_a_comma_culture()
    {
        await TableAsync("--to", "2025-11");
        (string, string) expected = (await File.ReadAllTextAsync(Out), await File.ReadAllTextAsync(Summary));
        // The build is culture-invariant, so naming a culture such as id-ID would change nothing.
        CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        comma.NumberFormat.NumberDecimalSeparator = ",";
        comma.NumberFormat.NegativeSign = "~";
        comma.DateTimeFormat.TimeSeparator = ".";
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = comma;

            Assert.Equal((0, ""), await TableAsync("--to", "2025-11", "--set", "strategy.size=20.0"));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }

        Assert.Equal(expected, (await File.ReadAllTextAsync(Out), await File.ReadAllTextAsync(Summary)));
    }

    [Fact]
    public async Task Rows_keep_their_order_when_runs_overlap()
    {
        await TableAsync("--to", "2025-11");
        string expected = await File.ReadAllTextAsync(Out);

        Assert.Equal((0, ""), await TableAsync("--to", "2025-11", "--parallel", "4"));

        Assert.Equal(expected, await File.ReadAllTextAsync(Out));
    }

    [Fact]
    public async Task Settings_of_the_strategy_the_charge_and_the_venue_can_be_changed()
    {
        Assert.Equal((0, ""), await TableAsync("--to", "2025-10", "--set", "strategy.size=10,charge.amount=25.5,venue.barExecution=closeOnly"));

        // 10 coins cost 1.00 to buy and 1.00 to sell.
        Assert.Equal("BTC,2025-10,none,,,972.50,2,0,0,0,0.00,-25.50,2.75,,", (await File.ReadAllLinesAsync(Out))[2]);
    }

    /// <summary>
    /// Ten coins trade per bar at most, so the 20 are bought in two bars and cannot be sold in the last one. What is left is counted at
    /// the last price, and nothing is paid for closing it.
    /// </summary>
    [Fact]
    public async Task A_run_too_large_to_close_counts_at_the_last_price()
    {
        Assert.Equal((0, ""), await TableAsync("--to", "2025-11", "--set", "venue.barVolumeShare=0.01"));

        string[] rows = await File.ReadAllLinesAsync(Out);
        Assert.Equal(
            [
                "BTC,2025-10,guard,,,988.25,4,1,1,0,0.90,-10.00,1.18,yes,",
                "BTC,2025-10,none,,,988.00,1,0,0,0,0.00,-10.00,1.20,yes,",
                "BTC,2025-11,guard,,,385.55,4,1,1,0,-1.80,-10.00,61.45,yes,",
            ],
            rows[1..4]);
        // The venue had sold this one before the end.
        Assert.StartsWith("BTC,2025-11,none,2025-11-10T05:00:00Z,2025-11-10T05:00:00Z,-202.80,", rows[4], StringComparison.Ordinal);
        Assert.EndsWith(",120.28,,", rows[4], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_the_run_that_is_too_large_counts_at_the_last_price()
    {
        // 19.5 coins per bar: the 19 of the guarded run can be sold in the last one.
        Assert.Equal((0, ""), await TableAsync("--to", "2025-10", "--set", "venue.barVolumeShare=0.0195"));

        Assert.Equal(
            ["BTC,2025-10,guard,,,985.90,6,1,1,0,0.90,-10.00,1.41,,", "BTC,2025-10,none,,,988.00,1,0,0,0,0.00,-10.00,1.20,yes,"],
            (await File.ReadAllLinesAsync(Out))[1..]);
    }

    [Fact]
    public async Task A_refused_order_exits_2()
    {
        (int code, string errors) = await TableAsync("--to", "2025-10", "--set", "strategy.size=100000");

        Assert.Equal(2, code);
        Assert.Contains("2 of 2 runs", errors, StringComparison.Ordinal);
        string[] unguarded = (await File.ReadAllLinesAsync(Out))[2].Split(',');
        Assert.Equal(["1000.00", "1", "0", "0", "1"], unguarded[5..10]);
    }

    [Fact]
    public async Task A_failed_run_exits_2_and_the_other_runs_stay()
    {
        (int code, string errors) = await TableAsync("--to", "2025-10", "--set", "strategy.size=7");

        Assert.Equal(2, code);
        Assert.Contains("1 of 2 runs", errors, StringComparison.Ordinal);
        string[] rows = await File.ReadAllLinesAsync(Out);
        Assert.Equal(3, rows.Length);
        Assert.StartsWith("BTC,2025-10,guard,,,,,,,,,,,,", rows[1], StringComparison.Ordinal);
        Assert.Equal(15, rows[1].Split(',').Length);
        Assert.NotEmpty(rows[1].Split(',')[14]);
        Assert.StartsWith("BTC,2025-10,none,,,988.60,2,", rows[2], StringComparison.Ordinal);
        Assert.Single(await File.ReadAllLinesAsync(Summary));
    }

    [Fact]
    public async Task A_month_the_archive_does_not_cover_is_a_failure()
    {
        (int code, string errors) = await TableAsync("--to", "2025-12");

        Assert.Equal(2, code);
        Assert.Contains("2 of 6 runs", errors, StringComparison.Ordinal);
        Assert.Equal(["BTC,2025-12,guard,,,,,,,,,,,,data", "BTC,2025-12,none,,,,,,,,,,,,data"], (await File.ReadAllLinesAsync(Out))[^2..]);
    }

    [Theory]
    [InlineData("2025-11-01T01:00:00Z")]
    [InlineData("2025-12-01T00:00:00Z")]
    public async Task A_month_without_its_first_or_last_hour_in_one_market_is_a_failure(string missing)
    {
        using SyntheticMarket gap = new() { ArchiveName = "table-BTCUSDT", MissingPerpBars = [missing] };
        await gap.WriteAsync("2025-10-01T01:00:00Z", [.. Enumerable.Repeat(100m, 61 * 24)]);
        Directory.Delete(_market.Archive, recursive: true);
        Directory.Move(gap.Archive, _market.Archive);

        (int code, string errors) = await TableAsync("--to", "2025-11");

        Assert.Equal(2, code);
        Assert.Contains("2 of 4 runs", errors, StringComparison.Ordinal);
        Assert.Equal(["BTC,2025-11,guard,,,,,,,,,,,,data", "BTC,2025-11,none,,,,,,,,,,,,data"], (await File.ReadAllLinesAsync(Out))[^2..]);
    }

    [Theory]
    [InlineData("strategy.worst=1")]
    [InlineData("charge.worst=1")]
    [InlineData("speed=1")]
    [InlineData("strategy.size")]
    [InlineData("strategy.size=many")]
    [InlineData("venue.barExecution=sideways")]
    public async Task Unknown_set_name_is_refused(string change)
    {
        (int code, string errors) = await TableAsync("--to", "2025-10", "--set", change);

        Assert.Equal(1, code);
        Assert.Contains($"--set {change}", errors, StringComparison.Ordinal);
        Assert.False(File.Exists(Out));
    }

    [Fact]
    public async Task Another_sheet_can_name_the_coins()
    {
        // The sheet of the entry stays as it is and has another coin.
        string sheet = await File.ReadAllTextAsync($"{_market.Root}/instruments.csv");
        await File.WriteAllTextAsync($"{_market.Root}/others.csv", sheet);
        await File.WriteAllTextAsync($"{_market.Root}/instruments.csv", sheet.Replace("BTC", "ETH", StringComparison.Ordinal));
        Directory.Move(_market.Archive, $"{_market.Root}/others-BTCUSDT");

        Assert.Equal((0, ""), await TableAsync("--to", "2025-10", "--coins", $"{_market.Root}/others.csv"));

        Assert.StartsWith("BTC,2025-10,guard,,,985.90,", (await File.ReadAllLinesAsync(Out))[1], StringComparison.Ordinal);
        Assert.Contains("others.csv has no ETHUSDT", (await TableAsync("--to", "2025-10", "--coins", $"{_market.Root}/others.csv", "--symbols", "ETHUSDT")).Errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_archive_is_named_and_not_made()
    {
        Directory.Move(_market.Archive, $"{_market.Root}/elsewhere");

        (int code, string errors) = await TableAsync("--to", "2025-10");

        Assert.Equal(1, code);
        Assert.Contains("table-BTCUSDT", errors, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_market.Archive));
    }

    [Fact]
    public async Task A_catalogPath_without_a_folder_is_not_looked_up_in_the_root_of_the_drive()
    {
        string config = await File.ReadAllTextAsync($"{_market.Root}/backtest.json");
        await File.WriteAllTextAsync($"{_market.Root}/backtest.json", config.Replace($"{_market.Root}/BTCUSDT", "BTCUSDT", StringComparison.Ordinal));

        (int code, string errors) = await TableAsync("--to", "2025-10");

        Assert.Equal(1, code);
        Assert.StartsWith("There is no archive table-BTCUSDT.", errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--parallel", "--to", "2025-10", "--parallel", "0")]
    [InlineData("--parallel", "--to", "2025-10", "--parallel", "two")]
    [InlineData("starts in 2025-10", "--to", "2025-09")]
    [InlineData("--to is missing", "--symbols", "BTCUSDT")]
    public async Task Options_that_make_no_sense_exit_with_1(string reason, params string[] arguments)
    {
        (int code, string errors) = await TableAsync(arguments);

        Assert.Equal(1, code);
        Assert.Contains(reason, errors, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", errors, StringComparison.Ordinal);
    }

    private async Task<(int Code, string Errors)> TableAsync(params string[] arguments)
    {
        using StringWriter errors = new();
        CommandLine tool = new() { Out = TextWriter.Null, Errors = errors };
        int code = await tool.RunAsync(["table", "--config", $"{_market.Root}/backtest.json", "--out", Out, .. arguments]);
        return (code, errors.ToString());
    }
}
