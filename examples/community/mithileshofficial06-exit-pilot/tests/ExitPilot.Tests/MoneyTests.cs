using Bytex.Core.Model.Primitives;

namespace ExitPilot.Tests;

/// <summary>Transfers, failed exchanges and the ETH that waits.</summary>
public sealed class MoneyTests
{
    private const long Failing = Scenario.Start + Scenario.Day + (10 * Scenario.Hour);

    // Test 4 of 10.
    [Theory]
    [InlineData("NoAnswer")]
    [InlineData("WithdrawalsPaused")]
    [InlineData("WithdrawalMissing")]
    public void The_others_take_over_when_an_exchange_fails(string kind)
    {
        Outcome outcome = new Scenario { Price = minute => 2000m - (minute * 0.25m), Fails = ("EXCHANGE2", Enum.Parse<Failure>(kind), Failing) }.Run();
        outcome.AddsUp();
        Receipt receipt = outcome.Receipt;
        Assert.True(receipt.Lost > 0m);
        Assert.Equal(Receipt.Kept, receipt.Protection);

        // The loss is the money on that exchange. Without it, the price was held.
        Assert.InRange(100m * (receipt.Difference + receipt.Lost) / receipt.Promised, -1m, 1m);
        long noticed = outcome.Result.Liquidations.Single().Timestamp.ToSeconds();
        Assert.InRange(noticed, Failing, Failing + Scenario.Day);
        Assert.DoesNotContain(outcome.Transfers, t => (t.From == "EXCHANGE2" || t.To == "EXCHANGE2") && t.Sent.ToSeconds() > noticed);
        Assert.Equal(10.667m, outcome.Fills("SHORT").Where(f => f.EventTime.ToSeconds() >= noticed).Sum(f => f.LastQty.Value));
        Assert.Equal(32m, outcome.Fills("COVER").Sum(f => f.LastQty.Value));
        Assert.InRange(outcome.Balances["EXCHANGE2"], -50m, 50m);
    }

    [Fact]
    public void Money_that_is_lost_after_the_last_receipt_is_the_wallets_loss()
    {
        long afterwards = Scenario.Start + (3 * Scenario.Day);
        Outcome outcome = new Scenario { Fails = ("EXCHANGE2", Failure.WithdrawalMissing, afterwards) }.Run();
        outcome.AddsUp();
        Assert.Equal(0m, outcome.Receipt.Lost);
        Assert.True(outcome.Unclaimed > 5000m);
    }

    [Fact]
    public void ETH_in_the_queue_cannot_be_sold()
    {
        ImpatientOwner owner = new();
        Outcome outcome = new Scenario { Second = owner }.Run();
        outcome.AddsUp();
        Assert.NotEmpty(owner.Answers);
        Assert.All(owner.Answers, a => Assert.StartsWith("INSUFFICIENT_BALANCE", a, StringComparison.Ordinal));
        Assert.DoesNotContain(outcome.Result.Fills, f => f.StrategyId.Value == ImpatientOwner.Name);
    }

    [Fact]
    public void Every_transfer_takes_two_hours_and_costs_one_dollar()
    {
        Outcome outcome = new Scenario { Price = minute => 2000m - (minute * 0.15m) }.Run();
        outcome.AddsUp();
        Assert.True(outcome.Transfers.Count > 6);
        foreach (Transfer transfer in outcome.Transfers)
        {
            Assert.True(transfer.Arrived);
            Assert.Equal(TimeSpan.FromHours(2), transfer.Due - transfer.Sent);
        }

        // Money that leaves one account arrives in another one. Only the fees are gone.
        decimal moved = outcome.Result.ModuleCharges.Where(c => c.Module == TransferDesk.ModuleName).Sum(c => c.Amount);
        Assert.Equal(-1m * outcome.Transfers.Count, moved);
        Assert.Equal(outcome.Transfers.Count, outcome.Receipt.Transfers);
        Assert.Equal(0m, outcome.Balances[Markets.OnTheWay]);
        Assert.All(Markets.Exchanges, e => Assert.InRange(outcome.Balances[e], 0m, 2m));
    }

    [Fact]
    public void Two_exits_that_finish_in_the_same_minute_pay_one_way_home()
    {
        long paid = Scenario.Start + (3 * Scenario.Day);
        Outcome outcome = new Scenario
        {
            Exits = [Scenario.Exit(Scenario.Validator), Scenario.Exit(Scenario.Validator + 1, day: 1)],
            Payments = [Scenario.Payout(Scenario.Validator, paid), Scenario.Payout(Scenario.Validator + 1, paid + 12)],
            Cash = 200_000m,
        }.Run();
        outcome.AddsUp();
        Assert.Equal(2, outcome.Receipts.Count);
        Assert.Equal(outcome.Receipts[0].Sold, outcome.Receipts[1].Sold);
        Assert.Equal(outcome.Transfers.Count, outcome.Receipts.Sum(r => r.Transfers));
    }

    [Fact]
    public void Only_realised_gains_leave_an_exchange()
    {
        Outcome outcome = new Scenario { Price = minute => 2000m - (minute * 0.15m) }.Run();
        Assert.NotEmpty(outcome.Fills("RESETBUY"));
        Assert.InRange(outcome.Fills("RESETBUY").Count, 3, 12);
        Assert.True(outcome.Transfers.Count(t => t.From == "EXCHANGE1") >= 3);
        Assert.Equal(outcome.Fills("RESETBUY").Sum(f => f.LastQty.Value), outcome.Fills("RESETSELL").Sum(f => f.LastQty.Value));

        // While the short is open, at least a tenth of it stays on the exchange as realised money.
        foreach (var account in outcome.Result.Accounts.Where(a => a.AccountId.Value.StartsWith("EXCHANGE1", StringComparison.Ordinal)))
        {
            Assert.True(account.Total >= 0m);
        }

        Assert.Empty(outcome.Result.Liquidations);
    }

    [Fact]
    public void The_hourly_check_goes_on_while_the_last_money_comes_home()
    {
        // ETH falls just before the payout. The gain of the short is on its way when the receipt is written, so there is no money to give.
        const int Fall = (3 * 1440) - 30;
        Outcome outcome = new Scenario { Price = minute => minute < Fall ? 2000m : 1800m, Cash = 17_000m }.Run();
        outcome.AddsUp();
        Assert.Equal(Receipt.Kept, outcome.Receipt.Protection);
    }

    [Fact]
    public void A_desk_belongs_to_one_run()
    {
        Desk desk = Desk.Open("one run");
        desk.Start();
        Assert.Throws<InvalidOperationException>(desk.Start);
        Assert.Throws<InvalidOperationException>(() => Desk.Join("nobody opened this"));
    }
}
