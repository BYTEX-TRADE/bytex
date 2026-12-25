namespace Bytex.Documents.Tests;

// A positive maxPercentOfBalance is a ceiling the document asked for, and only zero disables a ceiling.
// When the cache holds no account for the venue the free balance is unknown, not unlimited: percentOfBalance
// and riskPercent already send nothing in that state, so the ceiling beside them must fail closed too
// instead of letting the mode's full size through.
public sealed class SizingCeilingUnknownBalanceTests
{
    [Fact]
    public void A_balance_share_ceiling_with_no_known_balance_sends_nothing()
    {
        using NodeHarness h = new();
        var order = h.Create("act.order", new { side = "buy", sizing = new { mode = "fixed", value = 10m, maxPercentOfBalance = 1m } });
        h.Eval(order, 1, new() { ["trigger"] = true });
        Assert.Empty(h.Orders);

        using NodeHarness percent = new();
        var byPercent = percent.Create("act.order", new { side = "buy", sizing = new { mode = "percentOfBalance", value = 10m, maxPercentOfBalance = 1m } });
        percent.Eval(byPercent, 1, new() { ["trigger"] = true });
        Assert.Empty(percent.Orders);
    }

    [Fact]
    public void An_unknown_balance_ceiling_also_holds_when_a_notional_ceiling_is_set()
    {
        using NodeHarness h = new();
        var order = h.Create("act.order", new { side = "buy", sizing = new { mode = "fixed", value = 10m, maxNotional = 500m, maxPercentOfBalance = 1m } });
        h.Eval(order, 1, new() { ["trigger"] = true });
        Assert.Empty(h.Orders);
    }
}
