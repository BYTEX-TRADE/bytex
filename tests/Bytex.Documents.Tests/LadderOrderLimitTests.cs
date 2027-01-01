using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Documents.Tests;

// Why: the venue's largest order is a limit on one order, and act.ladder applied it to the total it splits, so a
// ladder whose rungs were each well within the limit placed a fraction of the size the document asked for.
public sealed class LadderOrderLimitTests
{
    private static CurrencyPair Limited(decimal? maxQuantity = null, decimal? maxNotional = null) => new(new InstrumentSpec
    {
        Id = Fixtures.BtcUsdt().Id,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MaxQuantity = maxQuantity is { } quantity ? new Quantity(quantity, 3) : null,
        MaxNotional = maxNotional is { } notional ? new Money(notional, Currencies.USDT) : null,
    });

    private static IReadOnlyList<decimal> Rungs(Instrument instrument, decimal total)
    {
        using NodeHarness h = new(instrument);
        var ladder = h.Create("act.ladder", new { levels = 4, sizing = new { value = total } }, ["from", "to"]);
        h.Eval(ladder, 1, new() { ["trigger"] = true, ["from"] = 100m, ["to"] = 97m });
        return h.Orders.Select(order => order.Quantity.Value).ToList();
    }

    [Fact]
    public void A_total_above_the_largest_order_is_still_split_in_full()
        => Assert.Equal([2m, 2m, 2m, 2m], Rungs(Limited(maxQuantity: 5m), 8m));

    [Fact]
    public void A_total_above_the_largest_notional_is_still_split_in_full()
        => Assert.Equal([5m, 5m, 5m, 5m], Rungs(Limited(maxNotional: 1_000m), 20m));

    [Fact]
    public void Each_rung_stops_at_the_largest_order()
        => Assert.Equal([5m, 5m, 5m, 5m], Rungs(Limited(maxQuantity: 5m), 40m));

    [Fact]
    public void Each_rung_stops_at_the_largest_notional_at_its_own_price()
        // 1,000 USDT at 100, 99, 98 and 97, rounded down to the lot.
        => Assert.Equal([10m, 10.101m, 10.204m, 10.309m], Rungs(Limited(maxNotional: 1_000m), 100m));

    [Fact]
    public void A_rung_cut_to_the_largest_order_is_reported_with_what_is_sent()
    {
        using NodeHarness h = new(Limited(maxQuantity: 5m));
        var ladder = h.Create("act.ladder", new { levels = 4, sizing = new { value = 40m } }, ["from", "to"]);
        h.Eval(ladder, 1, new() { ["trigger"] = true, ["from"] = 100m, ["to"] = 97m });
        Assert.Contains(h.Decisions, decision => decision.Kind == "sizing" && decision.Message.Contains("asked for 40") && decision.Message.Contains("allows 20"));
        Assert.Contains(h.Decisions, decision => decision.Kind == "order" && decision.Message.EndsWith("20 total", StringComparison.Ordinal));
    }

    [Fact]
    public void A_ladder_with_no_level_able_to_take_an_order_says_so()
    {
        // The venue states its notional limit in a currency the price does not value, so nothing can be sized.
        CurrencyPair instrument = new(new InstrumentSpec
        {
            Id = Fixtures.BtcUsdt().Id,
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            PricePrecision = 2,
            SizePrecision = 3,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.001m, 3),
            MaxNotional = new Money(1_000m, Currencies.USD),
        });
        using NodeHarness h = new(instrument);
        var ladder = h.Create("act.ladder", new { levels = 4, sizing = new { value = 8m } }, ["from", "to"]);
        h.Eval(ladder, 1, new() { ["trigger"] = true, ["from"] = 100m, ["to"] = 97m });
        Assert.Empty(h.Orders);
        Assert.Contains(h.Decisions, decision => decision.Kind == "skip");
        Assert.DoesNotContain(h.Decisions, decision => decision.Kind == "order");
    }
}
