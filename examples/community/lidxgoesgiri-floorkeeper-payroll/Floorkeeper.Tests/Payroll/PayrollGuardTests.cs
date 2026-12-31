using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;
using Floorkeeper.Tool;

namespace Floorkeeper.Tests.Payroll;

/// <summary>
/// The treasury in the Engine, on made-up prices: 25,000 for two paydays of 10,000, on 1 November and 1 December. The expected
/// orders and balances were worked out from the rule, apart from this code.
/// </summary>
public sealed class PayrollGuardTests
{
    private static readonly Currency _dollars = Currency.FromCode("USDT");

    [Fact]
    public async Task A_fall_of_45_percent_between_two_checks_leaves_every_wage_paid()
    {
        using SyntheticMarket market = new();
        await FallOnTheSecondDayAsync(market);

        BacktestResult result = await RunAsync(Config(market));

        Assert.Equal(["30 22:00 buy 0.2475", "30 23:00 sell 0.15681", "01 00:00 sell 0.06634", "29 00:00 sell 0.01211", "02 01:00 sell 0.01224"], Orders(result));
        AssertCashBeforeEveryPayday(result, hours: 24, atLeast: 10_200m);
        Assert.Equal(873.53105m, Balance(result));
    }

    [Fact]
    public async Task Without_the_guard_the_same_fall_leaves_a_wage_unpaid()
    {
        using SyntheticMarket market = new();
        await FallOnTheSecondDayAsync(market);

        BacktestResult result = await RunAsync(Config(market, guard: false));

        Assert.Equal(["30 22:00 buy 0.2475", "30 23:00 sell 0.09995", "29 00:00 sell 0.14755"], Orders(result));
        Assert.Equal(2, result.ModuleCharges.Count);
        Assert.Equal(-1_682.61025m, Balance(result));
        Assert.Equal(UnixNanos.Parse("2025-12-01T00:00:00Z"), result.EquityCurves[_dollars].First(point => point.Equity < 0m).Timestamp);
    }

    [Fact]
    public async Task A_fall_on_the_first_day_finds_the_wages_already_safe()
    {
        // Bought at 01:00 and checked at 02:00, before the fall of 05:00. A first check at midnight would come too late.
        using SyntheticMarket market = new();
        await market.WriteAsync("2025-10-30T01:00:00Z", [.. Hours(4, 100_000m), .. Hours(764, 55_000m)]);

        BacktestResult result = await RunAsync(Config(market));

        Assert.Equal(["30 01:00 buy 0.2475", "30 02:00 sell 0.15681", "31 00:00 sell 0.07362", "29 00:00 sell 0.00482", "01 00:00 sell 0.01225"], Orders(result));
        AssertCashBeforeEveryPayday(result, hours: 24, atLeast: 10_200m);
        Assert.Equal(873.53105m, Balance(result));
    }

    [Fact]
    public async Task A_rise_buys_coin_back_and_the_wages_are_still_raised_two_days_ahead()
    {
        // The run goes on for a day after the last payday, and nothing is traded in it.
        using SyntheticMarket market = new();
        await market.WriteAsync("2025-10-28T22:00:00Z", [.. Hours(2, 100_000m), .. Hours(818, 250_000m)]);

        BacktestResult result = await RunAsync(Config(market));

        Assert.Equal(
            ["28 22:00 buy 0.2475", "28 23:00 sell 0.15681", "29 00:00 buy 0.05432", "30 00:00 sell 0.03168", "29 00:00 sell 0.04005", "02 01:00 sell 0.07328"],
            Orders(result));
        AssertCashBeforeEveryPayday(result, hours: 24, atLeast: 10_200m);
        Assert.Equal(18_513.2365m, Balance(result));
    }

    [Fact]
    public async Task Without_rebalancing_a_fall_after_the_first_sale_is_left_alone()
    {
        // The first check sells what the guard sells. After that the next sale is the one for the second wage, at the price after the fall.
        using SyntheticMarket market = new();
        await FallOnTheSecondDayAsync(market);

        BacktestResult result = await RunAsync(Config(market, rebalance: false));

        Assert.Equal(["30 22:00 buy 0.2475", "30 23:00 sell 0.15681", "29 00:00 sell 0.07852", "02 01:00 sell 0.01217"], Orders(result));
        Assert.Equal(873.53105m, Balance(result));
    }

    [Fact]
    public async Task Without_rebalancing_a_rise_buys_nothing_back()
    {
        using SyntheticMarket market = new();
        await market.WriteAsync("2025-10-28T22:00:00Z", [.. Hours(2, 100_000m), .. Hours(818, 250_000m)]);

        BacktestResult result = await RunAsync(Config(market, rebalance: false));

        Assert.Equal(["28 22:00 buy 0.2475", "28 23:00 sell 0.15681", "29 00:00 sell 0.01728", "02 01:00 sell 0.07341"], Orders(result));
        Assert.Equal(18_540.3965m, Balance(result));
    }

    [Fact]
    public async Task Sales_that_fill_low_leave_every_wage_covered()
    {
        // The wage is raised two days ahead and fills 5% below the close. The check of the next day makes up for it, 5% too low again.
        using SyntheticMarket market = new() { Dips = [("2025-10-30T00:00:00Z", 225_000m), ("2025-10-31T00:00:00Z", 225_000m)] };
        await market.WriteAsync("2025-10-28T22:00:00Z", [.. Hours(2, 100_000m), .. Hours(818, 250_000m)]);

        BacktestResult result = await RunAsync(Config(market));

        AssertCashBeforeEveryPayday(result, hours: 1, atLeast: 10_000m);
        Assert.Equal(18_098.276875m, Balance(result));
    }

    [Fact]
    public async Task No_check_while_an_order_is_still_filling()
    {
        // 0.01 BTC fits in a bar, so the opening order ends in the 25th, past midnight. The first check comes with that bar.
        using SyntheticMarket market = new() { Volume = 0.1m };
        await market.WriteAsync("2025-10-28T22:00:00Z", Hours(30, 99_990m));

        BacktestResult result = await RunAsync(Config(market, closeAtEnd: false));

        Assert.Equal(["28 22:00 buy 0.24752", "29 22:00 sell 0.15682"], Orders(result));
    }

    [Theory]
    [InlineData(true, 4)]
    [InlineData(false, 3)]
    public async Task A_restart_changes_nothing(bool rebalance, int count)
    {
        // The 23 hours between two restarts move through the day and through the month, across both paydays. The second restart is after
        // the fall and before the next check: a strategy that forgot the last check would sell at once.
        using SyntheticMarket market = new();
        await FallOnTheSecondDayAsync(market);
        string config = Config(market, closeAtEnd: false, rebalance: rebalance);
        List<string> orders = Orders(await RunAsync(config));

        Assert.Equal(count, orders.Count);
        await Assert.AllAsync(Enumerable.Range(0, 33), async time => Assert.Equal(orders, Orders(await RestartAsync(config, afterHours: 23 * time))));
    }

    [Fact]
    public async Task A_restart_that_lost_the_state_finds_the_coin_and_does_not_buy_it_again()
    {
        using SyntheticMarket market = new();
        await FallOnTheSecondDayAsync(market);

        BacktestResult result = await RestartAsync(Config(market, closeAtEnd: false), afterHours: 0, keepState: false);

        Assert.Equal("30 22:00 buy 0.2475", Assert.Single(Orders(result), order => order.Contains("buy", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Wages_that_are_all_in_dollars_are_not_put_into_coin()
    {
        // After a deep fall nothing but the wages may be left, in dollars. A restart that lost its state then sees the same as a first start.
        using SyntheticMarket market = new();
        await market.WriteAsync("2025-10-28T22:00:00Z", Hours(30, 100_000m));

        BacktestResult result = await RunAsync(Config(market, money: "\"20400 USDT\"").Replace("\"openingShare\": 0.99,", "", StringComparison.Ordinal));

        Assert.Empty(result.Orders);
    }

    [Fact]
    public async Task Coin_that_is_there_already_is_the_treasury()
    {
        // What the opening order leaves behind: 0.2475 BTC, and 25,000 less the 24,750 it cost and the fee of 24.75.
        using SyntheticMarket market = new();
        await FallOnTheSecondDayAsync(market);
        List<string> bought = Orders(await RunAsync(Config(market, closeAtEnd: false)));

        BacktestResult result = await RunAsync(Config(market, closeAtEnd: false, money: "\"225.25 USDT\", \"0.2475 BTC\""));

        // There is no purchase to wait for, so the first check comes an hour earlier.
        Assert.Equal(["30 22:00 sell 0.15681", .. bought[2..]], Orders(result));
    }

    [Fact]
    public async Task Coin_from_before_the_start_is_sold_in_full_when_the_price_falls_twice()
    {
        // The Engine books the first sale of such coin as a short position, and cuts the next sale to the size of that position. The price
        // falls again an hour after the second check, so what was cut off has to be sold in the same hour.
        using SyntheticMarket market = new();
        await market.WriteAsync("2025-10-28T22:00:00Z", [.. Hours(3, 100_000m), .. Hours(24, 70_000m), .. Hours(792, 38_500m)]);

        BacktestResult result = await RunAsync(Config(market, closeAtEnd: false, money: "\"0 USDT\", \"0.4 BTC\""));

        Assert.Equal(["28 22:00 sell 0.00882", "30 00:00 sell 0.16762", "31 00:00 sell 0.18231", "29 00:00 sell 0.01524"], OrdersPerHour(result));
        AssertCashBeforeEveryPayday(result, hours: 24, atLeast: 10_200m, money: 0m);
    }

    [Fact]
    public async Task A_wage_due_an_hour_after_the_start_is_raised_from_the_coin()
    {
        using SyntheticMarket market = new();
        await market.WriteAsync("2025-10-31T23:00:00Z", Hours(723, 100_000m));

        BacktestResult result = await RunAsync(Config(market, closeAtEnd: false, money: "\"0 USDT\", \"0.25 BTC\""));

        AssertCashBeforeEveryPayday(result, hours: 1, atLeast: 10_200m, money: 0m);
    }

    [Theory]
    [InlineData("dollars")]
    [InlineData("coin")]
    public async Task A_gap_smaller_than_the_smallest_order_is_left_open(string limitIn)
    {
        // The sale for the first wage fills a little low, so 3 of 10,200 dollars are missing. Selling for them would be refused every hour.
        using SyntheticMarket market = new()
        {
            SmallestOrder = limitIn == "dollars" ? 5m : null,
            SmallestQuantity = limitIn == "coin" ? 0.00005m : null,
            Dips = [("2025-10-30T00:00:00Z", 99_734m)],
        };
        await market.WriteAsync("2025-10-28T22:00:00Z", Hours(76, 100_000m));

        BacktestResult result = await RunAsync(Config(market, guard: false, closeAtEnd: false));

        Assert.Equal(["28 22:00 buy 0.2475", "30 00:00 sell 0.09995"], Orders(result));
        var paid = result.Accounts.First(row => row.Timestamp == Assert.Single(result.ModuleCharges).Timestamp && row.Currency.Equals(_dollars));
        Assert.InRange(paid.Total, 195m, 199.99m);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task A_refused_sale_is_tried_again_with_the_next_candle(bool afterARestart, bool rebalance)
    {
        using SyntheticMarket market = new();
        await market.WriteAsync("2025-10-28T10:00:00Z", Hours(5, 100_000m));
        using EngineRun engine = new();

        BacktestResult result = await engine.RunWithHaltAsync(
            Config(market, closeAtEnd: false, rebalance: rebalance),
            from: UnixNanos.Parse("2025-10-28T10:00:00Z"),
            to: UnixNanos.Parse("2025-10-28T11:00:00Z"),
            thenRestart: afterARestart);

        Assert.Equal(["28 10:00 buy 0.2475", "28 11:00 sell 0.15681", "28 12:00 sell 0.15681"], Orders(result));
        Assert.Equal([OrderStatus.Filled, OrderStatus.Denied, OrderStatus.Filled], result.Orders.Select(order => order.Status));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_rebalancing_a_refused_sale_for_a_wage_is_tried_again_for_that_wage_only(bool afterARestart)
    {
        // With 50,000 for wages of 20,000 the first check needs no dollars. The price halves before the first wage is raised. Taken for a
        // first check, the second try would sell 0.30458 for the wage after that as well.
        using SyntheticMarket market = new();
        await market.WriteAsync("2025-10-28T22:00:00Z", [.. Hours(3, 100_000m), .. Hours(47, 50_000m)]);
        using EngineRun engine = new();

        BacktestResult result = await engine.RunWithHaltAsync(
            Config(market, closeAtEnd: false, money: "\"50000 USDT\"", rebalance: false),
            from: UnixNanos.Parse("2025-10-29T23:00:00Z"),
            to: UnixNanos.Parse("2025-10-30T00:00:00Z"),
            thenRestart: afterARestart);

        Assert.Equal(["28 22:00 buy 0.495", "30 00:00 sell 0.19539", "30 01:00 sell 0.19539"], Orders(result));
        Assert.Equal([OrderStatus.Filled, OrderStatus.Denied, OrderStatus.Filled], result.Orders.Select(order => order.Status));
    }

    [Fact]
    public async Task A_margin_account_stops_the_run()
    {
        // There the coin is a position and no balance: the strategy would take all of the money for cash.
        using SyntheticMarket market = new();
        await market.WriteAsync("2025-10-28T22:00:00Z", Hours(3, 100_000m));
        using EngineRun engine = new();

        BacktestResult result = await engine.RunAsync(Config(market).Replace("\"cash\"", "\"margin\"", StringComparison.Ordinal));

        Assert.Equal(["PayrollGuard-001"], result.FaultedStrategies);
        Assert.Contains(engine.Errors, error => error.Contains("cash account", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_perpetual_market_stops_the_run()
    {
        using SyntheticMarket market = new();
        await market.WriteAsync("2025-10-28T22:00:00Z", Hours(3, 100_000m));
        using EngineRun engine = new();

        BacktestResult result = await engine.RunAsync(Config(market)
            .Replace("\"cash\"", "\"margin\"", StringComparison.Ordinal)
            .Replace(SyntheticMarket.SpotBars, SyntheticMarket.PerpBars, StringComparison.Ordinal));

        Assert.Equal(["PayrollGuard-001"], result.FaultedStrategies);
        Assert.Contains(engine.Errors, error => error.Contains("'bars'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_table_counts_the_dollars_of_the_account_and_not_the_coin()
    {
        // Two months at one price: 25,000 less the wages of 20,000, and less 0.1% of the 24,750 that were bought and then sold. With the
        // wages the drawdown is 80.20%, without them it is what the fees took: 49.50 of 25,000.
        using SyntheticMarket market = new() { ArchiveName = "table-BTCUSDT" };

        Assert.Equal(
            ["BTC,2025-10,guard,,,4950.50,4,0,2,0,0.00,-20000.00,80.20,0.20,,", "BTC,2025-10,none,,,4950.50,4,0,2,0,0.00,-20000.00,80.20,0.20,,"],
            await TableAsync(market));
    }

    [Fact]
    public async Task A_table_measures_the_drawdown_from_the_highest_peak_with_the_paid_wages_in_it()
    {
        // Without the guard 0.2475 BTC are bought and 0.09995 sold for the first wage. A week after that payday the price doubles for a day.
        // Then the other 0.14755 BTC are worth 29,510, 210.255 dollars are left and 10,000 have been paid: 39,720.255. After that the price
        // is 100,000 again, and all that is missing of the 25,000 in the end is 49.50 for fees.
        using SyntheticMarket market = new() { ArchiveName = "table-BTCUSDT" };

        string[] without = (await TableAsync(market, [.. Hours(38 * 24, 100_000m), .. Hours(24, 200_000m), .. Hours(22 * 24, 100_000m)]))[1].Split(',');

        // 14,769.755 of 39,720.255.
        Assert.Equal(("none", "37.18"), (without[2], without[13]));
    }

    [Fact]
    public async Task A_table_marks_a_wage_that_the_cash_did_not_cover()
    {
        // Without the guard the two sales for the first wage fill a quarter below the close: 9,561 dollars for a wage of 10,000. The coin
        // that is left is worth more than what is missing, so the treasury as a whole is never below zero.
        using SyntheticMarket market = new() { ArchiveName = "table-BTCUSDT", Dips = [("2025-10-30T00:00:00Z", 50_000m), ("2025-10-31T00:00:00Z", 50_000m)] };

        string[][] rows = [.. (await TableAsync(market)).Select(row => row.Split(','))];

        Assert.Equal([["guard", ""], ["none", "2025-11-01T00:00:00Z"]], rows.Select(row => new[] { row[2], row[4] }));
    }

    [Fact]
    public async Task A_coin_that_leaves_the_venue_is_sold_at_its_last_price_and_has_to_cover_the_wages_still_due()
    {
        // The price falls to 55,000 on 10 November, and from the 15th on there is none. Without the guard the treasury of October has 0.14755
        // BTC and 210.255 dollars then. They bring 8,317.39 for the last wage. A treasury can also be opened in the month in which its coin
        // leaves, and in none after it.
        using SyntheticMarket market = new() { ArchiveName = "table-BTCUSDT" };
        decimal[] prices = [.. Hours(40 * 24, 100_000m), .. Hours(5 * 24, 55_000m)];

        string[][] rows = [.. (await TableAsync(market, prices, lastMonth: "2025-11", to: "2025-12")).Select(row => row.Split(','))];

        Assert.Equal(["2025-10 guard", "2025-10 none", "2025-11 guard", "2025-11 none"], rows.Select(row => $"{row[1]} {row[2]}"));
        Assert.All(rows, row => Assert.Equal(("-20000.00", ""), (row[11], row[^1])));
        Assert.Equal(("2025-12-01T00:00:00Z", "-1682.61"), (rows[1][4], rows[1][5]));
        Assert.Equal("", rows[0][4]);
    }

    [Fact]
    public async Task A_table_does_not_take_the_end_of_a_short_archive_for_the_last_price_of_a_coin()
    {
        // The coin leaves in December, and the archive was made for a table that did not need that month.
        using SyntheticMarket market = new() { ArchiveName = "table-BTCUSDT" };

        string[] rows = await TableAsync(market, Hours(45 * 24, 100_000m), lastMonth: "2025-12", to: "2025-11", code: 2);

        Assert.Equal(4, rows.Length);
        Assert.All(rows, row => Assert.EndsWith(",data", row, StringComparison.Ordinal));
    }

    /// <summary>The rows from October 2025 on, at a price of 100,000 unless there are others.</summary>
    private static async Task<string[]> TableAsync(SyntheticMarket market, decimal[]? prices = null, string? lastMonth = null, string to = "2025-10", int code = 0)
    {
        await market.WriteAsync("2025-10-01T01:00:00Z", prices ?? Hours(61 * 24, 100_000m));
        await File.WriteAllTextAsync($"{market.Root}/instruments.csv", $"""
            symbol,market,from,priceStep,sizeStep,marginInit,marginMaint,makerFee,takerFee{(lastMonth is null ? "" : ",to")}
            BTCUSDT,spot,2025-10,0.01,0.00001,0.20,0.20,0.001,0.001{(lastMonth is null ? "" : $",{lastMonth}")}
            """);
        await File.WriteAllTextAsync($"{market.Root}/backtest.json", Config(market).Replace(
            "\"closePositionsAtEnd\"",
            "\"start\": \"2025-10-01T01:00:00Z\", \"end\": \"2025-12-01T00:00:00Z\", \"closePositionsAtEnd\"",
            StringComparison.Ordinal));
        using StringWriter errors = new();
        CommandLine tool = new() { Out = TextWriter.Null, Errors = errors };

        Assert.Equal(code, await tool.RunAsync(["table", "--config", $"{market.Root}/backtest.json", "--to", to, "--out", $"{market.Root}/payrolls.csv"]));
        Assert.Equal(code == 0, errors.ToString().Length == 0);
        return (await File.ReadAllLinesAsync($"{market.Root}/payrolls.csv"))[1..];
    }

    /// <summary>The price falls at 01:00 on 31 October, an hour after a check. The bars go on to 2 December, 01:00.</summary>
    private static Task FallOnTheSecondDayAsync(SyntheticMarket market) =>
        market.WriteAsync("2025-10-30T22:00:00Z", [.. Hours(3, 100_000m), .. Hours(769, 55_000m)]);

    private static decimal[] Hours(int count, decimal price) => [.. Enumerable.Repeat(price, count)];

    private static string Config(SyntheticMarket market, bool guard = true, bool closeAtEnd = true, string money = "\"25000 USDT\"", bool rebalance = true) => $$"""
        {
          "engine": {
            "runId": "payroll-test",
            "tradingRuntime": { "moduleHostId": "BACKTESTER-001", "environment": "backtest", "loadState": false, "saveState": false }
          },
          "venues": [
            {
              "venue": "BINANCE", "omsType": "netting", "accountType": "cash",
              "startingBalances": [{{money}}], "barExecution": "ohlcPath", "barVolumeShare": 0.10,
              "modules": [
                {
                  "name": "floorkeeper.monthlyCharge",
                  "parameters": { "amount": "10000", "currency": "USDT", "months": "2", "onlyWhileOpen": "false", "label": "wage" }
                }
              ]
            }
          ],
          "data": [
            { "catalogPath": "{{market.Archive}}", "dataKind": "bars", "candleSeries": "{{SyntheticMarket.SpotBars}}" }
          ],
          "strategies": [
            {
              "providerId": "bytex.importable", "name": "Floorkeeper.Strategies.Payroll.PayrollGuard",
              "payload": {
                "strategyId": "PayrollGuard-001", "guard": {{(guard ? "true" : "false")}}, "rebalance": {{(rebalance ? "true" : "false")}}, "openingShare": 0.99,
                "bars": "{{SyntheticMarket.SpotBars}}", "wage": 10000, "months": 2
              }
            }
          ],
          "closePositionsAtEnd": {{(closeAtEnd ? "true" : "false")}}
        }
        """;

    private static async Task<BacktestResult> RunAsync(string config)
    {
        using EngineRun engine = new();
        BacktestResult result = await engine.RunAsync(config);
        Assert.Empty(engine.Errors);
        Assert.Empty(result.FaultedStrategies);
        return result;
    }

    private static async Task<BacktestResult> RestartAsync(string config, int afterHours, bool keepState = true)
    {
        using EngineRun engine = new();
        BacktestResult result = await engine.RunWithRestartAsync(config, UnixNanos.Parse("2025-10-30T22:00:00Z").Add(TimeSpan.FromHours(afterHours)), keepState);
        Assert.Empty(engine.Errors);
        return result;
    }

    /// <summary>Adds up the trades, so the check does not rest on the numbers the strategy saw.</summary>
    private static void AssertCashBeforeEveryPayday(BacktestResult result, int hours, decimal atLeast, decimal money = 25_000m)
    {
        Assert.Equal(2, result.ModuleCharges.Count);
        Assert.All(result.ModuleCharges, payday =>
        {
            UnixNanos before = payday.Timestamp.Subtract(TimeSpan.FromHours(hours));
            decimal traded = result.Fills
                .Where(fill => fill.EventTime <= before)
                .Sum(fill => ((fill.Side == OrderSide.Buy ? -1m : 1m) * fill.LastQty.Value * fill.LastPx.Value) - fill.Commission.Amount);
            decimal paid = result.ModuleCharges.Where(charge => charge.Timestamp < payday.Timestamp).Sum(charge => charge.Amount);
            Assert.InRange(money + traded + paid, atLeast, decimal.MaxValue);
        });
    }

    private static List<string> Orders(BacktestResult result) => [.. result.Orders.Select(order => string.Create(
        CultureInfo.InvariantCulture,
        $"{order.CreatedTime.ToDateTimeOffset():dd HH:mm} {(order.Side == OrderSide.Buy ? "buy" : "sell")} {order.Quantity.Value:G29}"))];

    /// <summary>The same with the orders of one hour added up. All of them are on the same side.</summary>
    private static List<string> OrdersPerHour(BacktestResult result) => [.. result.Orders.GroupBy(order => (order.CreatedTime, order.Side)).Select(hour => string.Create(
        CultureInfo.InvariantCulture,
        $"{hour.Key.CreatedTime.ToDateTimeOffset():dd HH:mm} {(hour.Key.Side == OrderSide.Buy ? "buy" : "sell")} {hour.Sum(order => order.FilledQuantity.Value):G29}"))];

    private static decimal Balance(BacktestResult result) => result.Currencies.Single(money => money.Currency.Equals(_dollars)).EndingBalance;
}
