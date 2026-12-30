using System.Text.Json;
using Xunit;

namespace DepthWedge.Tests;

public sealed class ModelValueTests
{
    private const decimal Scale = 26_771_144_400m;

    private static DepthWedgeModel Model(Func<DepthWedgeConfig, DepthWedgeConfig>? change = null) => new(W.Config(change));

    private static decimal? Last(DepthWedgeModel model, string ring)
    {
        using JsonDocument json = JsonDocument.Parse(model.Save());
        JsonElement last = json.RootElement.GetProperty(ring).EnumerateArray().Last();
        return last.ValueKind == JsonValueKind.Null ? null : last.GetDecimal();
    }

    private static Ladder Book(long k, params (decimal Bid, decimal BidSize, decimal Ask, decimal AskSize)[] rungs) => new(
        W.Base + k * 30 * W.Second,
        [.. rungs.Select(r => new Level(r.Bid, r.BidSize))], [.. rungs.Select(r => new Level(r.Ask, r.AskSize))]);

    // Hand computed: mid 10000.0 in every case.
    public static TheoryData<decimal, decimal, decimal> OneLevelWedge => new()
    {
        { 3m, 1m, 0.05m }, { 1m, 3m, -0.05m }, { 2m, 2m, 0m }, { 9m, 1m, 0.08m }, { 1m, 9m, -0.08m }, { 7m, 3m, 0.04m },
    };

    [Theory]
    [MemberData(nameof(OneLevelWedge))]
    public void Micro_price_wedge_of_one_level_leans_to_the_heavy_bid(decimal bidSize, decimal askSize, decimal wedge)
    {
        DepthWedgeModel model = Model();
        model.OnBook(Book(1, (9999.9m, bidSize, 10000.1m, askSize)).ToBook());
        Assert.Equal(wedge, Last(model, "Wedge"));
    }

    [Fact]
    public void Two_levels_are_weighted_one_and_one_half()
    {
        DepthWedgeModel model = Model();
        // L0: 0.1*3 - 0.1*1 = 0.2. L1: (0.2*2 - 0.2*6) / 2 = -0.4. Sizes 4 + 8/2 = 8. Wedge -0.2 / 8.
        model.OnBook(Book(1, (9999.9m, 3m, 10000.1m, 1m), (9999.8m, 2m, 10000.2m, 6m)).ToBook());
        Assert.Equal(-0.025m, Last(model, "Wedge"));
    }

    [Fact]
    public void Three_levels_use_weight_one_third_on_the_third()
    {
        DepthWedgeModel model = Model();
        // Only level 2 is imbalanced: (0.3*5 - 0.3*2)/3 = 0.3; sizes (2 + 2/2 + 7/3).
        model.OnBook(Book(1, (9999.9m, 1m, 10000.1m, 1m), (9999.8m, 1m, 10000.2m, 1m), (9999.7m, 5m, 10000.3m, 2m)).ToBook());
        Assert.Equal(Math.Round(0.3m / (2m + 1m + 7m / 3m), 20), Math.Round(Last(model, "Wedge")!.Value, 20));
    }

    [Theory]
    [InlineData(1, 0.05)]
    [InlineData(25, -0.025)]
    public void Depth_one_ignores_deeper_levels(int depth, double expected)
    {
        DepthWedgeModel model = Model(c => c with { DepthLevels = depth });
        model.OnBook(Book(1, (9999.9m, 3m, 10000.1m, 1m), (9999.8m, 2m, 10000.2m, 6m)).ToBook());
        Assert.Equal((decimal)expected, Last(model, "Wedge"));
    }

    // Previous book: bid 9999.9 x 4, ask 10000.1 x 7. Bid flow: up = +new, down = -old, equal = new - old.
    // Ask flow: down = -new, up = +old, equal = old - new.
    public static TheoryData<decimal, decimal, decimal, decimal, decimal> OfiCases => new()
    {
        { 10000.0m, 3m, 10000.1m, 7m, 3m },
        { 9999.8m, 3m, 10000.1m, 7m, -4m },
        { 9999.9m, 3m, 10000.1m, 7m, -1m },
        { 9999.9m, 9m, 10000.1m, 7m, 5m },
        { 9999.9m, 4m, 10000.2m, 2m, 7m },
        { 9999.9m, 4m, 10000.0m, 2m, -2m },
        { 9999.9m, 4m, 10000.1m, 2m, 5m },
        { 9999.9m, 4m, 10000.1m, 11m, -4m },
        { 10000.0m, 3m, 10000.2m, 2m, 10m },
        { 9999.8m, 3m, 10000.0m, 2m, -6m },
        { 10000.0m, 3m, 10000.0m, 2m, 1m },
        { 9999.8m, 3m, 10000.2m, 2m, 3m },
        { 9999.9m, 4m, 10000.1m, 7m, 0m },
    };

    [Theory]
    [MemberData(nameof(OfiCases))]
    public void Ofi_of_one_level_compares_prices_on_each_side(decimal bid, decimal bidSize, decimal ask, decimal askSize, decimal ofi)
    {
        DepthWedgeModel model = Model();
        model.OnBook(Book(1, (9999.9m, 4m, 10000.1m, 7m)).ToBook());
        model.OnBook(Book(2, (bid, bidSize, ask, askSize)).ToBook());
        Assert.Equal(ofi * Scale, Last(model, "Ofi"));
    }

    [Theory]
    [InlineData(0, 1.0)]
    [InlineData(1, 0.5)]
    [InlineData(2, 0.333333333333)]
    [InlineData(4, 0.2)]
    [InlineData(9, 0.1)]
    [InlineData(24, 0.04)]
    public void Ofi_at_level_L_is_weighted_one_over_one_plus_L(int level, double weight)
    {
        DepthWedgeModel model = Model();
        Ladder first = Ladder.Simple(W.Base, 10000m, 2m, 2m, 25);
        Level[] bids = [.. first.Bids];
        bids[level] = bids[level] with { Size = 5m };
        model.OnBook(first.ToBook());
        model.OnBook((first with { Time = W.Base + 30 * W.Second, Bids = bids }).ToBook());
        Assert.Equal((decimal)weight * 3m, Math.Round(Last(model, "Ofi")!.Value / Scale, 11), 10);
    }

    [Fact]
    public void The_first_book_has_zero_flow_and_only_levels_on_both_books_count()
    {
        DepthWedgeModel model = Model();
        model.OnBook(Ladder.Simple(W.Base, 10000m, 2m, 2m, 1).ToBook());
        Assert.Equal(0m, Last(model, "Ofi"));
        model.OnBook(Ladder.Simple(W.Base + 30 * W.Second, 10000m, 3m, 2m, 3).ToBook());
        Assert.Equal(1m * Scale, Last(model, "Ofi"));
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(3, 0)]
    [InlineData(0, 0)]
    public void A_missing_side_gives_no_wedge_and_no_signal(int bids, int asks)
    {
        DepthWedgeModel model = Model(c => c with { GateBps = 0m });
        Ladder full = Ladder.Simple(W.Base, 10000m, 2m, 2m);
        Assert.Equal(0, model.OnBook((full with { Bids = [.. full.Bids.Take(bids)], Asks = [.. full.Asks.Take(asks)] }).ToBook()));
        Assert.Null(Last(model, "Wedge"));
        Assert.Null(Last(model, "Mids"));
        Assert.Equal(0m, Last(model, "Ofi"));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(5, 2)]
    [InlineData(25, 7)]
    public void Levels_missing_on_one_side_drop_the_pair(int bids, int asks)
    {
        Ladder uneven = Ladder.Simple(W.Base, 10000m, 3m, 1m, 25);
        uneven = uneven with { Bids = [.. uneven.Bids.Take(bids)], Asks = [.. uneven.Asks.Take(asks)] };
        Ladder even = Ladder.Simple(W.Base, 10000m, 3m, 1m, Math.Min(bids, asks));
        DepthWedgeModel a = Model();
        DepthWedgeModel b = Model();
        a.OnBook(uneven.ToBook());
        b.OnBook(even.ToBook());
        Assert.Equal(Last(b, "Wedge"), Last(a, "Wedge"));
    }

    [Fact]
    public void A_zero_size_ladder_is_an_empty_book()
    {
        DepthWedgeModel model = Model();
        Assert.Equal(0, model.OnBook(Ladder.Simple(W.Base, 10000m, 0m, 0m).ToBook()));
        Assert.Null(Last(model, "Wedge"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void Wedge_and_ofi_match_the_straightforward_formulas_on_random_ladders(int seed)
    {
        DepthWedgeModel model = Model();
        var reference = new Reference(25, 240, 120, 28m);
        foreach (Ladder book in Ladder.Random(seed, 120))
        {
            model.OnBook(book.ToBook());
            reference.OnBook(book);
            Assert.InRange(Last(model, "Wedge")!.Value - reference.LastWedge!.Value, -0.000000000001m, 0.000000000001m);
            Assert.InRange(Last(model, "Ofi")!.Value / Scale - reference.LastOfi!.Value, -0.000000000001m, 0.000000000001m);
        }
    }
}
