using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;

namespace Floorkeeper.Tests.Loan;

/// <summary>The loan in the Engine, on made-up prices. The expected orders and balances were worked out by hand from the rule.</summary>
public sealed class LoanGuardTests
{
    private const string _start = "2025-10-01T01:00:00Z";

    [Fact]
    public async Task A_fall_of_45_percent_between_two_checks_is_survived_only_with_the_guard()
    {
        using SyntheticMarket market = new();
        await market.WriteAsync(_start, [.. Hours(4, 100_000m), .. Hours(2, 55_000m)]);

        BacktestResult with = await RunAsync(Config(market));
        BacktestResult without = await RunAsync(Config(market, guard: false));

        Assert.Equal(["01 01:00 buy 0.2 coin", "01 02:00 sell 0.076 perp", "01 06:00 sell 0.2 coin", "01 06:00 buy 0.076 perp"], Orders(with));
        Assert.Empty(with.Liquidations);
        Assert.Equal(4_383.11m, Balance(with));
        Assert.Equal(UnixNanos.Parse("2025-10-01T05:00:00Z"), Assert.Single(without.Liquidations).Timestamp);
        Assert.Equal(969m, Balance(without));
    }

    [Fact]
    public async Task A_short_that_costs_too_much_is_swapped_for_a_coin_sale_until_funding_calms_down()
    {
        using SyntheticMarket market = Expensive();
        await market.WriteAsync(_start, [.. Hours(28, 100_000m), .. Hours(6, 90_000m)]);

        BacktestResult result = await RunAsync(Config(market));

        Assert.Equal(
            [
                "01 01:00 buy 0.2 coin", "01 02:00 sell 0.076 perp",
                "01 20:00 buy 0.076 perp", "01 20:00 sell 0.04395 coin",
                "02 08:00 sell 0.018 perp",
                "02 10:00 sell 0.15605 coin", "02 10:00 buy 0.018 perp",
            ],
            Orders(result));
        Assert.Equal(8_346.2405m, Balance(result));
    }

    [Fact]
    public async Task A_rise_buys_the_short_back_and_stops_at_zero()
    {
        using SyntheticMarket market = new();
        await market.WriteAsync(_start, [.. Hours(2, 100_000m), .. Hours(4, 160_000m), .. Hours(4, 250_000m), .. Hours(5, 400_000m)]);

        BacktestResult result = await RunAsync(Config(market));

        Assert.Equal(
            [
                "01 01:00 buy 0.2 coin", "01 02:00 sell 0.076 perp",
                "01 04:00 buy 0.025 perp", "01 08:00 buy 0.04 perp", "01 12:00 buy 0.011 perp",
                "01 15:00 sell 0.2 coin",
            ],
            Orders(result));
        Assert.Equal(59_087m, Balance(result));
    }

    [Fact]
    public async Task Without_a_loan_there_is_nothing_to_guard_and_no_interest()
    {
        using SyntheticMarket market = new();
        await market.WriteAsync("2025-10-31T20:00:00Z", [.. Hours(5, 100_000m), .. Hours(8, 40_000m)]);

        BacktestResult result = await RunAsync(Config(market)
            .Replace("\"guard\": true", "\"guard\": true, \"openingLtv\": 0", StringComparison.Ordinal)
            .Replace("\"amount\": \"50\"", "\"amount\": \"0\"", StringComparison.Ordinal));

        Assert.Equal(["31 20:00 buy 0.1 coin", "01 08:00 sell 0.1 coin"], Orders(result));
        Assert.Empty(result.ModuleCharges);
        Assert.Equal(3_986m, Balance(result));
    }

    [Fact]
    public async Task A_missing_bar_moves_the_check_to_the_next_hour()
    {
        using SyntheticMarket market = new() { MissingPerpBars = ["2025-10-01T04:00:00Z"] };
        await market.WriteAsync(_start, [.. Hours(2, 100_000m), .. Hours(7, 90_000m)]);

        BacktestResult result = await RunAsync(Config(market));

        Assert.Equal(
            [
                "01 01:00 buy 0.2 coin", "01 02:00 sell 0.076 perp", "01 05:00 sell 0.008 perp",
                "01 09:00 sell 0.2 coin", "01 09:00 buy 0.084 perp",
            ],
            Orders(result));
        Assert.Equal(8_714.06m, Balance(result));
    }

    [Fact]
    public async Task No_new_order_while_one_is_still_filling()
    {
        // 0.01 BTC fits in a bar, so opening takes 20 hours and the first short 8. The check of midnight waits until 03:00.
        using SyntheticMarket market = new() { Volume = 0.1m };
        await market.WriteAsync(_start, [.. Hours(24, 100_000m), .. Hours(4, 90_000m)]);

        BacktestResult result = await RunAsync(Config(market, closeAtEnd: false));

        Assert.Equal(["01 01:00 buy 0.2 coin", "01 20:00 sell 0.076 perp", "02 03:00 sell 0.016 perp"], Orders(result));
    }

    [Fact]
    public async Task After_a_liquidation_there_are_no_orders_and_no_interest()
    {
        using SyntheticMarket market = new();
        await market.WriteAsync("2025-10-31T20:00:00Z", [.. Hours(2, 100_000m), .. Hours(3, 20_000m), .. Hours(8, 100_000m)]);

        BacktestResult result = await RunAsync(Config(market));

        Assert.All(result.Liquidations, row => Assert.Equal(UnixNanos.Parse("2025-10-31T22:00:00Z"), row.Timestamp));
        Assert.Equal(["31 20:00 buy 0.2 coin", "31 21:00 sell 0.076 perp"], Orders(result)[..2]);
        Assert.Equal(2 + result.Liquidations.Count, result.TotalOrders);
        Assert.Empty(result.ModuleCharges);
    }

    [Fact]
    public async Task A_liquidation_that_takes_several_bars_is_left_alone()
    {
        // 0.05 BTC fits in a bar: the coin is forced out over 06:00 to 09:00, across the check of 08:00.
        using SyntheticMarket market = new() { Volume = 0.5m };
        await market.WriteAsync(_start, [.. Hours(5, 100_000m), .. Hours(8, 20_000m)]);

        BacktestResult result = await RunAsync(Config(market));

        Assert.Equal(["01 01:00 buy 0.2 coin", "01 04:00 sell 0.076 perp"], Orders(result)[..2]);
        Assert.Equal(2 + result.Liquidations.Count, result.TotalOrders);
        Assert.Equal(UnixNanos.Parse("2025-10-01T09:00:00Z"), result.Fills.Max(fill => fill.EventTime));
    }

    [Fact]
    public async Task The_same_file_gives_the_same_run()
    {
        using SyntheticMarket market = Expensive();
        await market.WriteAsync(_start, [.. Hours(28, 100_000m), .. Hours(6, 90_000m)]);

        BacktestResult first = await RunAsync(Config(market));
        BacktestResult second = await RunAsync(Config(market));

        Assert.Equal(7, first.Fills.Count);
        Assert.Equal(Orders(first), Orders(second));
        Assert.Equal(first.Fills.Select(Row), second.Fills.Select(Row));
        Assert.Equal(first.Funding, second.Funding);
        Assert.Equal(Balance(first), Balance(second));

        static object Row(FillReportRow fill) => (fill.MarketKey, fill.Side, fill.LastQty, fill.LastPx, fill.Commission, fill.EventTime);
    }

    [Fact]
    public async Task A_restart_after_any_hour_changes_nothing()
    {
        // The costly funding of the first day still counts after midnight, so the strategy has to remember all three: that the loan is
        // open, the last check, and what the short paid.
        using SyntheticMarket market = Expensive();
        await market.WriteAsync(_start, [.. Hours(28, 100_000m), .. Hours(6, 90_000m)]);
        string config = Config(market, closeAtEnd: false);
        List<string> orders = Orders(await RunAsync(config));

        Assert.Equal(5, orders.Count);
        await Assert.AllAsync(Enumerable.Range(0, 34), async hour => Assert.Equal(orders, Orders(await RestartAsync(config, hour))));
    }

    [Fact]
    public async Task A_restart_that_lost_the_state_finds_the_coin_and_does_not_buy_it_again()
    {
        using SyntheticMarket market = new();
        await market.WriteAsync(_start, [.. Hours(4, 100_000m), .. Hours(6, 90_000m)]);

        BacktestResult result = await RestartAsync(Config(market, closeAtEnd: false), afterHours: 4, keepState: false);

        // The bar of 05:00 was the last one before the restart. The next one brings a check, and does not wait for 08:00.
        Assert.Equal(["01 01:00 buy 0.2 coin", "01 02:00 sell 0.076 perp", "01 06:00 sell 0.008 perp"], Orders(result));
    }

    [Fact]
    public async Task Coin_is_sold_when_the_free_margin_cannot_carry_a_new_short()
    {
        // The first short needs 9,880 free. The balance is 9,980, and 4,000 of it is held for the coin.
        using SyntheticMarket market = new() { PerpMarginInit = 0.65m };
        await market.WriteAsync(_start, Hours(6, 100_000m));

        BacktestResult result = await RunAsync(Config(market));

        Assert.Equal(["01 01:00 buy 0.2 coin", "01 02:00 sell 0.04318 coin", "01 06:00 sell 0.15682 coin"], Orders(result));
        Assert.All(result.Orders, order => Assert.Equal(OrderStatus.Filled, order.Status));
        Assert.Equal(9_960m, Balance(result));
    }

    [Fact]
    public async Task A_loss_on_paper_is_not_free_margin()
    {
        // At 78,000 a bigger short needs 1,155.96 free. The balance has 3,012.20 that nothing holds, but 2,728 of it is lost on paper.
        using SyntheticMarket market = new() { PerpMarginInit = 0.39m };
        await market.WriteAsync(_start, [.. Hours(2, 100_000m), .. Hours(3, 78_000m)]);

        BacktestResult result = await RunAsync(Config(market));

        Assert.Equal(
            [
                "01 01:00 buy 0.2 coin", "01 02:00 sell 0.076 perp", "01 04:00 sell 0.01055 coin",
                "01 05:00 sell 0.18945 coin", "01 05:00 buy 0.076 perp",
            ],
            Orders(result));
        Assert.Equal(7_229.636m, Balance(result));
    }

    [Fact]
    public async Task A_profit_on_paper_is_not_free_margin_either()
    {
        // The rise costs the short 10,800, which leaves the balance 833 below zero. At 220,000 the coin is still 24,000 up, on paper only.
        using SyntheticMarket market = new();
        await market.WriteAsync(_start, [.. Hours(2, 100_000m), .. Hours(4, 160_000m), .. Hours(4, 250_000m), .. Hours(4, 400_000m), .. Hours(3, 220_000m)]);

        BacktestResult result = await RunAsync(Config(market));

        Assert.Equal(
            [
                "01 01:00 buy 0.2 coin", "01 02:00 sell 0.076 perp",
                "01 04:00 buy 0.025 perp", "01 08:00 buy 0.04 perp", "01 12:00 buy 0.011 perp",
                "01 16:00 sell 0.03453 coin", "01 17:00 sell 0.16547 coin",
            ],
            Orders(result));
        Assert.Equal(23_123m, Balance(result));
    }

    [Fact]
    public async Task With_no_allowance_for_funding_coin_is_sold_and_a_short_is_never_opened()
    {
        using SyntheticMarket market = new();
        await market.WriteAsync(_start, [.. Hours(4, 100_000m), .. Hours(5, 90_000m)]);

        BacktestResult result = await RunAsync(Config(market).Replace("\"guard\": true", "\"guard\": true, \"maxFundingPerDay\": 0", StringComparison.Ordinal));

        Assert.Equal(["01 01:00 buy 0.2 coin", "01 02:00 sell 0.04318 coin", "01 08:00 sell 0.01003 coin", "01 09:00 sell 0.14679 coin"], Orders(result));
        Assert.Equal(8_393.3682m, Balance(result));
    }

    [Fact]
    public async Task After_a_fall_that_no_short_can_cover_coin_is_sold_and_the_rise_that_follows_is_survived()
    {
        // At 33,000 even a short on all 0.2 BTC would not be enough. It would also leave the loan nothing to gain: the lender would
        // sell it at 45,000, because what must be covered grows with the price.
        using SyntheticMarket market = new();
        await market.WriteAsync(_start, [.. Hours(4, 100_000m), .. Hours(4, 33_000m), .. Hours(3, 45_000m)]);

        BacktestResult result = await RunAsync(Config(market));

        Assert.Equal(
            [
                "01 01:00 buy 0.2 coin", "01 02:00 sell 0.076 perp",
                "01 08:00 buy 0.076 perp", "01 08:00 sell 0.12057 coin",
                "01 11:00 sell 0.07943 coin",
            ],
            Orders(result));
        Assert.Empty(result.Liquidations);
        Assert.Equal(2_612.55284m, Balance(result));
    }

    [Fact]
    public async Task Funding_stamped_at_the_check_counts_at_the_next_one()
    {
        using SyntheticMarket market = new() { Funding = [("2025-10-01T08:00:00Z", -0.003m), ("2025-10-01T08:00:00.008Z", -0.003m)] };
        await market.WriteAsync(_start, Hours(13, 100_000m));

        BacktestResult result = await RunAsync(Config(market));

        Assert.Equal(
            [
                "01 01:00 buy 0.2 coin", "01 02:00 sell 0.076 perp", "01 12:00 buy 0.076 perp", "01 12:00 sell 0.04395 coin",
                "01 13:00 sell 0.15605 coin",
            ],
            Orders(result));
        Assert.Equal(9_906.8m, Balance(result));
    }

    [Fact]
    public async Task A_refused_opening_is_logged_with_its_reason_and_nothing_follows()
    {
        using SyntheticMarket market = new();
        await market.WriteAsync(_start, Hours(6, 100_000m));
        using EngineRun engine = new();

        BacktestResult result = await engine.RunAsync(Config(market).Replace("\"defaultLeverage\": 100", "\"defaultLeverage\": 1", StringComparison.Ordinal));

        Assert.Equal(OrderStatus.Denied, Assert.Single(result.Orders).Status);
        Assert.Contains("INSUFFICIENT_MARGIN", Assert.Single(engine.Errors), StringComparison.Ordinal);
        Assert.Equal(10_000m, Balance(result));
    }

    [Fact]
    public async Task Swapped_markets_stop_the_run()
    {
        using SyntheticMarket market = new();
        await market.WriteAsync(_start, Hours(3, 100_000m));
        string swapped = Config(market)
            .Replace($"\"spotBars\": \"{SyntheticMarket.SpotBars}\"", $"\"spotBars\": \"{SyntheticMarket.PerpBars}\"", StringComparison.Ordinal)
            .Replace($"\"perpBars\": \"{SyntheticMarket.PerpBars}\"", $"\"perpBars\": \"{SyntheticMarket.SpotBars}\"", StringComparison.Ordinal);
        using EngineRun engine = new();

        BacktestResult result = await engine.RunAsync(swapped);

        Assert.Equal(["LoanGuard-001"], result.FaultedStrategies);
        Assert.Contains(engine.Errors, error => error.Contains("'spotBars'", StringComparison.Ordinal));
    }

    private static decimal[] Hours(int count, decimal price) => [.. Enumerable.Repeat(price, count)];

    /// <summary>The short pays 0.3% twice on the first day, which is more than the 0.5% a day it may cost.</summary>
    private static SyntheticMarket Expensive() => new()
    {
        Funding = [("2025-10-01T08:00:00Z", -0.003m), ("2025-10-01T16:00:00Z", -0.003m), ("2025-10-02T00:00:00Z", 0m)],
    };

    private static string Config(SyntheticMarket market, bool guard = true, bool closeAtEnd = true) => $$"""
        {
          "engine": {
            "runId": "loan-test",
            "tradingRuntime": { "moduleHostId": "BACKTESTER-001", "environment": "backtest", "loadState": false, "saveState": false }
          },
          "venues": [
            {
              "venue": "BINANCE", "omsType": "netting", "accountType": "margin",
              "startingBalances": ["10000 USDT"], "defaultLeverage": 100, "barExecution": "ohlcPath", "barVolumeShare": 0.10,
              "modules": [
                {
                  "name": "floorkeeper.monthlyCharge",
                  "parameters": { "amount": "50", "currency": "USDT", "months": "12", "onlyWhileOpen": "true", "label": "interest" }
                }
              ]
            }
          ],
          "data": [
            { "catalogPath": "{{market.Archive}}", "dataKind": "bars", "candleSeries": "{{SyntheticMarket.PerpBars}}" },
            { "catalogPath": "{{market.Archive}}", "dataKind": "bars", "candleSeries": "{{SyntheticMarket.SpotBars}}" },
            { "catalogPath": "{{market.Archive}}", "dataKind": "funding", "marketKey": "bx-market:v2/BINANCE/BTCUSDT-PERP" }
          ],
          "strategies": [
            {
              "providerId": "bytex.importable", "name": "Floorkeeper.Strategies.Loan.LoanGuard",
              "payload": {
                "strategyId": "LoanGuard-001", "guard": {{(guard ? "true" : "false")}},
                "spotBars": "{{SyntheticMarket.SpotBars}}", "perpBars": "{{SyntheticMarket.PerpBars}}"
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
        AssertTheShortNeverExceedsTheCoin(result);
        return result;
    }

    private static async Task<BacktestResult> RestartAsync(string config, int afterHours, bool keepState = true)
    {
        using EngineRun engine = new();
        BacktestResult result = await engine.RunWithRestartAsync(config, UnixNanos.Parse(_start).Add(TimeSpan.FromHours(afterHours)), keepState);
        Assert.Empty(engine.Errors);
        return result;
    }

    /// <summary>Looks at every moment before the venue or the end of the run closed the positions.</summary>
    private static void AssertTheShortNeverExceedsTheCoin(BacktestResult result)
    {
        UnixNanos closing = result.Liquidations.Select(row => row.Timestamp).Append(result.BacktestEnd!.Value).Min();
        decimal coin = 0m;
        decimal perp = 0m;
        foreach (FillReportRow fill in result.Fills.Where(fill => fill.EventTime < closing))
        {
            decimal signed = fill.Side == OrderSide.Buy ? fill.LastQty.Value : -fill.LastQty.Value;
            coin += IsPerp(fill.MarketKey.ToString()) ? 0m : signed;
            perp += IsPerp(fill.MarketKey.ToString()) ? signed : 0m;
            Assert.InRange(-perp, 0m, coin);
        }
    }

    private static List<string> Orders(BacktestResult result) => [.. result.Orders.Select(order => string.Create(
        CultureInfo.InvariantCulture,
        $"{order.CreatedTime.ToDateTimeOffset():dd HH:mm} {(order.Side == OrderSide.Buy ? "buy" : "sell")} {order.Quantity.Value:G29} {(IsPerp(order.MarketKey.ToString()) ? "perp" : "coin")}"))];

    private static decimal Balance(BacktestResult result) => Assert.Single(result.Currencies).EndingBalance;

    private static bool IsPerp(string market) => market.EndsWith("-PERP", StringComparison.Ordinal);
}
