using Bytex.Core.Model.Primitives;

namespace ExitPilot.Tests;

/// <summary>What an owner gets, in small backtests with made-up prices.</summary>
public sealed class ProtectionTests
{
    private const decimal OnePercent = 1m;
    private const int SixInTheMorning = 360;

    private static readonly UnixNanos Payout = UnixNanos.FromSeconds(Scenario.Start + (3 * Scenario.Day));

    [Fact]
    public void Keeps_the_price_when_ETH_falls()
    {
        Outcome outcome = new Scenario { Price = minute => 2000m - (minute * 0.1m) }.Run();
        outcome.AddsUp();
        Receipt receipt = outcome.Receipt;
        Assert.Equal(2000m - ((SixInTheMorning - 1) * 0.1m), receipt.Price);
        Assert.Equal(32m * receipt.Price, receipt.Promised);
        Assert.Equal(Receipt.Kept, receipt.Protection);
        Assert.InRange(receipt.Percent, -OnePercent, OnePercent);
        Assert.True(receipt.WithoutProtection < receipt.Promised * 0.85m);
    }

    [Fact]
    public void Gives_up_the_gain_when_ETH_rises()
    {
        Outcome outcome = new Scenario { Price = minute => 2000m + (minute * 0.1m) }.Run();
        outcome.AddsUp();
        Assert.InRange(outcome.Receipt.Percent, -OnePercent, OnePercent);
        Assert.True(outcome.Receipt.WithoutProtection > outcome.Receipt.Promised * 1.15m);
    }

    [Fact]
    public void The_short_opens_in_the_next_minute_and_equals_the_ETH()
    {
        Outcome outcome = new Scenario().Run();
        Assert.Equal([10.667m, 10.667m, 10.666m], outcome.Fills("SHORT").Select(f => f.LastQty.Value));

        // Accepted at 06:00:35. The order goes out at 06:01:00 and fills at the opening price of the candle that ends at 06:02:00.
        Assert.All(outcome.Fills("SHORT"), f => Assert.Equal(Scenario.Start + (6 * Scenario.Hour) + 120, f.EventTime.ToSeconds()));
    }

    [Fact]
    public void ETH_and_short_are_closed_together_half_an_hour_after_the_payout()
    {
        Outcome outcome = new Scenario().Run();
        long expected = Payout.ToSeconds() + (32 * Scenario.Minute);
        Assert.Equal(32m, outcome.Fills("SALE").Sum(f => f.LastQty.Value));
        Assert.Equal(32m, outcome.Fills("COVER").Sum(f => f.LastQty.Value));
        Assert.All(outcome.Fills("SALE").Concat(outcome.Fills("COVER")), f => Assert.Equal(expected, f.EventTime.ToSeconds()));
    }

    // Test 1 of 10.
    [Fact]
    public void A_small_payment_is_not_the_payout()
    {
        Outcome outcome = new Scenario
        {
            Payments =
            [
                Scenario.Payout(Scenario.Validator, Scenario.Start + Scenario.Day, 0.0155m),
                Scenario.Payout(Scenario.Validator, Scenario.Start + (2 * Scenario.Day) + Scenario.Hour, 0.0149m),
                Scenario.Payout(Scenario.Validator, Payout.ToSeconds()),
            ],
        }.Run();
        outcome.AddsUp();
        Assert.All(outcome.Fills("COVER"), f => Assert.True(f.EventTime > Payout));
        Assert.Equal(Payout.ToSeconds(), outcome.Receipt.Paid);
    }

    // Test 2 of 10.
    [Fact]
    public void A_penalised_validator_sells_what_came_back()
    {
        Outcome outcome = new Scenario { Payments = [Scenario.Payout(Scenario.Validator, Payout.ToSeconds(), 31.974656520m)] }.Run();
        outcome.AddsUp();
        Assert.Equal(31.9746m, Assert.Single(outcome.Fills("SALE")).LastQty.Value);
        Assert.InRange(outcome.Receipt.Percent, -OnePercent, OnePercent);
    }

    [Fact]
    public void The_short_waits_for_a_payout_that_comes_one_lap_late()
    {
        long late = Payout.ToSeconds() + (8 * Scenario.Day);
        Outcome outcome = new Scenario { Days = 12, Price = minute => 2000m - (minute * 0.02m), Payments = [Scenario.Payout(Scenario.Validator, late)] }.Run();
        outcome.AddsUp();
        Assert.True(outcome.Receipt.Expected < late - (7 * Scenario.Day));
        Assert.All(outcome.Fills("COVER"), f => Assert.True(f.EventTime.ToSeconds() > late));
        Assert.InRange(outcome.Receipt.Percent, -OnePercent, OnePercent);
    }

    // Test 3 of 10.
    [Fact]
    public void Without_cash_the_protection_ends_once_and_the_receipt_says_so()
    {
        // Up by 60% on the second day, then down to half of the first price.
        Outcome outcome = new Scenario
        {
            Cash = 20_000m,
            Price = minute => minute < 1440 ? 2000m : minute < 2400 ? 2000m + ((minute - 1440) * 1.25m) : Math.Max(1000m, 3200m - ((minute - 2400) * 2m)),
        }.Run();
        outcome.AddsUp();
        Receipt receipt = outcome.Receipt;
        Assert.StartsWith("ended ", receipt.Protection, StringComparison.Ordinal);
        Assert.Equal(3, outcome.Fills("SHORT").Count);
        Assert.Equal(32m, outcome.Fills("STOP").Concat(outcome.Fills("REST")).Sum(f => f.LastQty.Value));
        Assert.True(receipt.Percent < -OnePercent);
        Assert.Empty(outcome.Result.Liquidations);
    }

    [Fact]
    public void With_cash_left_a_new_deposit_is_sent_after_a_stop_and_the_short_opens_again()
    {
        // Up by 40% within a minute: the stop order is hit, and there is enough cash to go on.
        Outcome outcome = new Scenario { Price = minute => minute < 1500 ? 2000m : 2800m }.Run();
        outcome.AddsUp();
        Assert.Equal(6, outcome.Fills("SHORT").Count);
        Assert.Equal(32m, outcome.Fills("COVER").Sum(f => f.LastQty.Value));
        Assert.Equal(Receipt.Kept, outcome.Receipt.Protection);
    }

    [Fact]
    public void Without_enough_cash_for_the_deposits_there_is_no_promise()
    {
        Outcome outcome = new Scenario { Cash = 10_000m }.Run();
        outcome.AddsUp();
        Assert.StartsWith("no promise", outcome.Receipt.Protection, StringComparison.Ordinal);
        Assert.Empty(outcome.Result.Fills);
        Assert.Empty(outcome.Transfers);
    }

    // Test 5 of 10.
    [Fact]
    public void Twenty_exits_on_one_day_get_one_receipt_each()
    {
        int[] validators = [.. Enumerable.Range(0, 20).Select(i => Scenario.Validator + (i * 1000))];
        Outcome outcome = new Scenario
        {
            Cash = 1_000_000m,
            Price = minute => 2000m - (minute * 0.05m),
            Exits = [.. validators.Select(v => Scenario.Exit(v))],
            Payments = [.. validators.Select((v, i) => Scenario.Payout(v, Payout.ToSeconds() - (i * 600)))],
        }.Run();
        outcome.AddsUp();
        Assert.Equal(validators, outcome.Receipts.Select(r => r.Validator).Order());
        Assert.All(outcome.Receipts, r => Assert.InRange(r.Percent, -OnePercent, OnePercent));
        Assert.Equal(20 * 32m, outcome.Fills("SHORT").Sum(f => f.LastQty.Value));
        Assert.Equal(-20 * 32m, outcome.Result.ModuleCharges.Where(c => c.Currency == Currencies.ETH && c.Amount < 0m).Sum(c => c.Amount));
    }

    // Test 6 of 10.
    [Fact]
    public void A_payout_that_is_listed_twice_counts_once()
    {
        Payment payout = Scenario.Payout(Scenario.Validator, Payout.ToSeconds());
        Outcome twice = new Scenario { Payments = [payout, payout, payout with { Time = payout.Time + Scenario.Hour }] }.Run();
        Outcome once = new Scenario { Payments = [payout] }.Run();
        twice.AddsUp();
        Assert.Equal(once.Receipt, twice.Receipt);
        Assert.Equal(32m, twice.Result.ModuleCharges.Where(c => c.Currency == Currencies.ETH && c.Amount > 0m).Sum(c => c.Amount));
    }

    // Test 7 of 10.
    [Fact]
    public void Nothing_before_the_payout_depends_on_when_it_comes()
    {
        static decimal Price(int minute) => 2000m + (300m * (decimal)Math.Sin(minute / 700d));
        Outcome early = new Scenario { Days = 5, Price = Price, FundingRate = 0.0001m }.Run();
        Outcome late = new Scenario { Days = 5, Price = Price, FundingRate = 0.0001m, Payments = [Scenario.Payout(Scenario.Validator, Payout.ToSeconds() + Scenario.Day)] }.Run();
        Assert.Equal(Before(early), Before(late));
        Assert.NotEmpty(Before(early));

        static List<string> Before(Outcome outcome) =>
        [
            .. outcome.Result.Orders.Where(o => o.CreatedTime < Payout).Select(o => $"{o.CreatedTime} {o.ClientOrderId} {o.Side} {o.Quantity}"),
            .. outcome.Result.ModuleCharges.Where(c => c.Timestamp < Payout).Select(c => $"{c.Timestamp} {c.Amount} {c.Reason}"),
        ];
    }

    // Test 8 of 10.
    [Fact]
    public void The_short_follows_the_ETH_that_was_really_sold()
    {
        // From the payout on, a minute of the wallet's market takes only about 10 ETH.
        int payoutMinute = 3 * 1440;
        Outcome outcome = new Scenario { WalletVolume = minute => minute < payoutMinute ? 10_000m : 100m }.Run();
        outcome.AddsUp();
        Assert.True(outcome.Fills("SALE").Count > 1);
        Assert.Equal(32m, outcome.Fills("SALE").Sum(f => f.LastQty.Value));

        // One minute after the first part of the sale, the short is again as large as the ETH that is left.
        UnixNanos first = outcome.Fills("SALE")[0].EventTime;
        UnixNanos next = first.AddNanos(UnixNanos.NanosPerMinute);
        decimal left = 32m - outcome.Fills("SALE").Where(f => f.EventTime <= first).Sum(f => f.LastQty.Value);
        decimal open = outcome.Fills("SHORT").Where(f => f.EventTime <= next).Sum(f => f.LastQty.Value) - outcome.Fills("COVER").Where(f => f.EventTime <= next).Sum(f => f.LastQty.Value);
        Assert.InRange(open - left, -0.003m, 0m);
    }

    [Fact]
    public void An_order_that_was_not_filled_is_sent_again()
    {
        // Nobody trades on the exchanges for ten minutes, just when the short has to be closed.
        int closing = (3 * 1440) + 31;
        Outcome outcome = new Scenario { Volume = minute => minute >= closing && minute < closing + 10 ? 0m : 10_000m, WalletVolume = _ => 10_000m }.Run();
        outcome.AddsUp();
        Assert.Contains(outcome.Result.Orders, o => o.ClientOrderId.Value.Contains("COVER", StringComparison.Ordinal) && o.FilledQuantity.Value == 0m);
        Assert.Equal(32m, outcome.Fills("COVER").Sum(f => f.LastQty.Value));
    }

    // Test 10 of 10.
    [Fact]
    public void The_receipt_shows_what_the_funding_cost()
    {
        // The short pays 0.2% every eight hours.
        Outcome outcome = new Scenario { FundingRate = -0.002m }.Run();
        outcome.AddsUp();
        Receipt receipt = outcome.Receipt;
        int settlements = outcome.Result.Funding.Count / 3;
        Assert.InRange(receipt.Funding, (-32m * 2000m * 0.002m * settlements) - 0.01m, (-32m * 2000m * 0.002m * settlements) + 0.01m);
        Assert.Equal(outcome.Result.Funding.Sum(f => f.Amount), receipt.Funding, 4);
        Assert.True(receipt.Percent < -OnePercent);
    }
}
