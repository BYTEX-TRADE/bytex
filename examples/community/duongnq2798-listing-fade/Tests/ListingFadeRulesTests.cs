using Bytex.Core.Model.Primitives;
using Xunit;

namespace ListingFade.Tests;

public sealed class ListingFadeRulesTests
{
    private static readonly ListingFadeConfig Config = new() { HedgeMarketKey = Market.Key(Market.Hedge) };

    [Theory]
    [InlineData("2025-01-02T11:00:00Z", 3, "2025-01-06T00:00:00Z")] // opened 10:00, so the listing day itself does not count
    [InlineData("2025-01-02T01:00:00Z", 3, "2025-01-05T00:00:00Z")] // opened at midnight, so it does
    [InlineData("2025-01-03T00:00:00Z", 3, "2025-01-06T00:00:00Z")] // opened 23:00
    [InlineData("2025-01-02T11:00:00Z", 0, "2025-01-03T00:00:00Z")]
    public void Entry_is_due_after_complete_utc_days(string firstBarClose, int waitDays, string due) =>
        Assert.Equal(UnixNanos.Parse(due), ListingFadeRules.EntryDue(UnixNanos.Parse(firstBarClose), waitDays));

    [Theory]
    [InlineData(0.3)]
    [InlineData(0.5)]
    [InlineData(1.0)]
    public void A_fill_at_the_stop_costs_the_risk_budget_whatever_the_stop_distance(double stop)
    {
        decimal notional = ListingFadeRules.ShortNotional(100_000m, 0.01m, (decimal)stop);
        decimal quantity = notional / 2m;
        Assert.Equal(1_000m, quantity * (ListingFadeRules.StopPrice(2m, (decimal)stop) - 2m), precision: 6);
    }

    [Fact]
    public void Entries_are_blocked_by_slots_monthly_loss_and_gross_exposure()
    {
        Assert.Null(ListingFadeRules.EntryBlock(Config, 9, 36_000m, 2_000m, 100_000m, 100_000m));
        Assert.NotNull(ListingFadeRules.EntryBlock(Config, 10, 36_000m, 2_000m, 100_000m, 100_000m));
        Assert.NotNull(ListingFadeRules.EntryBlock(Config, 9, 36_000m, 2_000m, 97_000m, 100_000m));
        Assert.NotNull(ListingFadeRules.EntryBlock(Config, 9, 46_001m, 2_000m, 100_000m, 100_000m));
    }
}
