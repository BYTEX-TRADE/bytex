using Xunit;

namespace TaxJar.Tests;

// Every expected number here was worked out by hand from the rule "31.2% of each winning sale, losses ignored".
public sealed class TaxLedgerTests
{
    private static DateTimeOffset Utc(int y, int m, int d, int h = 0, int min = 0) => new(y, m, d, h, min, 0, TimeSpan.Zero);

    [Fact]
    public void A_winning_sale_puts_31_point_2_percent_in_the_jar()
    {
        TaxLedger ledger = new(new TaxRules());
        ledger.RecordSale(Utc(2023, 5, 1), 1_000m);

        // 1000 x 0.30 = 300, plus 4% cess on 300 = 12.
        Assert.Equal(312m, ledger.Jar);
        Assert.Equal(1_000m, ledger.YearProfit);
        Assert.False(ledger.TaxExceedsProfit);
    }

    [Fact]
    public void A_losing_year_still_owes_tax()
    {
        TaxLedger ledger = new(new TaxRules());
        ledger.RecordSale(Utc(2023, 5, 1), 1_000m);
        ledger.RecordSale(Utc(2023, 6, 1), -1_500m);
        ledger.RecordSale(Utc(2023, 7, 1), 200m);

        // Profit 1000 - 1500 + 200 = -300. Tax 312 + 62.40 = 374.40, with nothing off for the loss.
        Assert.Equal(-300m, ledger.YearProfit);
        Assert.Equal(374.40m, ledger.Jar);
        Assert.True(ledger.TaxExceedsProfit);
    }

    [Fact]
    public void Tax_can_exceed_a_profit_that_is_still_positive()
    {
        TaxLedger ledger = new(new TaxRules());
        ledger.RecordSale(Utc(2023, 5, 1), 1_000m);
        ledger.RecordSale(Utc(2023, 6, 1), -688m);

        // Profit 312, tax 312: equal is not more.
        Assert.False(ledger.TaxExceedsProfit);
        ledger.RecordSale(Utc(2023, 6, 2), -1m);
        Assert.True(ledger.TaxExceedsProfit);
    }

    [Fact]
    public void A_year_that_only_lost_owes_nothing_and_is_not_stopped_by_tax()
    {
        TaxLedger ledger = new(new TaxRules());
        ledger.RecordSale(Utc(2023, 5, 1), -500m);
        Assert.Equal(0m, ledger.Jar);
        Assert.False(ledger.TaxExceedsProfit);
    }

    [Fact]
    public void The_year_turns_at_midnight_on_1_April_in_India_not_in_UTC()
    {
        TaxLedger ledger = new(new TaxRules());

        // 18:29 UTC on 31 March is 23:59 in India; one minute later it is 1 April there.
        ledger.RecordSale(Utc(2023, 3, 31, 18, 29), 1_000m);
        Assert.Equal(2022, ledger.Year);
        Assert.Equal(312m, ledger.Jar);

        ledger.AdvanceTo(Utc(2023, 3, 31, 18, 30));
        Assert.Equal(2023, ledger.Year);
        Assert.Equal(0m, ledger.Jar);
        Assert.Equal(0m, ledger.YearProfit);
        Assert.Equal(312m, ledger.PaidOut);
        Assert.Equal(new TaxYear(2022, 1_000m, 312m), Assert.Single(ledger.FinishedYears));
    }

    [Fact]
    public void A_loss_is_not_carried_into_the_next_year()
    {
        TaxLedger ledger = new(new TaxRules());
        ledger.RecordSale(Utc(2023, 1, 1), -5_000m);
        ledger.RecordSale(Utc(2023, 4, 2), 100m);
        Assert.Equal(31.2m, ledger.Jar);
        Assert.Equal(100m, ledger.YearProfit);
    }

    [Fact]
    public void Another_country_can_let_losses_reduce_the_tax_and_start_the_year_elsewhere()
    {
        TaxLedger ledger = new(new TaxRules { Rate = 0.20m, LossesReduceTax = true, YearStartMonth = 1, UtcOffsetMinutes = 0 });
        ledger.RecordSale(Utc(2023, 5, 1), 1_000m);
        ledger.RecordSale(Utc(2023, 6, 1), -400m);

        // 20% of 600.
        Assert.Equal(120m, ledger.Jar);
        ledger.AdvanceTo(Utc(2024, 1, 1));
        Assert.Equal(120m, ledger.PaidOut);
    }

    [Fact]
    public void A_saved_ledger_carries_on_exactly()
    {
        TaxLedger before = new(new TaxRules());
        before.RecordSale(Utc(2023, 2, 1), 100m);
        before.RecordSale(Utc(2023, 5, 1), 1_000m);
        before.RecordSale(Utc(2023, 6, 1), -900m);

        TaxLedger after = new(new TaxRules());
        after.Load(before.Save());
        Assert.Equal(31.2m, after.PaidOut);
        Assert.Equal(312m, after.Jar);
        Assert.Equal(100m, after.YearProfit);
        Assert.True(after.TaxExceedsProfit);
        Assert.Equal(before.FinishedYears, after.FinishedYears);
        Assert.Equal(2023, after.Year);
    }
}
