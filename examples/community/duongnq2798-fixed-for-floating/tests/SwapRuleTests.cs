using Bytex.Core.Model.Identifiers;

namespace FixedForFloating.Tests;

public sealed class SwapRuleTests
{
    private const decimal Perpetual = 100m;
    private const decimal Neutral = 0.1095m;

    private static readonly MarketKey Near = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT_220325");
    private static readonly MarketKey Far = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT_220624");

    private static readonly FixedForFloatingConfig Config = new() { Perpetuals = [] };

    [Fact]
    public void The_fixed_rate_is_the_premium_scaled_to_a_year()
    {
        // 1% over 36.5 days is a tenth of a year's worth.
        Assert.Equal(0.1m, SwapRule.FixedRate(101m, Perpetual, 36.5m), 12);
        Assert.Equal(-0.1m, SwapRule.FixedRate(99m, Perpetual, 36.5m), 12);
    }

    [Fact]
    public void Expected_floating_starts_at_the_trailing_rate_and_ends_at_the_neutral_one()
    {
        Assert.Equal(0.5m, SwapRule.ExpectedFloating(0.5m, Neutral, 14m, 0m));
        Assert.Equal(0.5, (double)SwapRule.ExpectedFloating(0.5m, Neutral, 14m, 0.01m), 3);
        Assert.Equal((double)Neutral, (double)SwapRule.ExpectedFloating(0.5m, Neutral, 14m, 100_000m), 3);
    }

    [Fact]
    public void Expected_floating_is_the_average_of_a_decay_with_the_given_half_life()
    {
        const int Steps = 100_000;
        double sum = 0d;
        for (int i = 0; i < Steps; i++)
        {
            double day = 60d * (i + 0.5d) / Steps;
            sum += 0.1095d + (0.39d * Math.Pow(0.5d, day / 14d));
        }

        Assert.Equal(sum / Steps, (double)SwapRule.ExpectedFloating(0.4995m, Neutral, 14m, 60m), 7);
    }

    [Fact]
    public void Enters_only_when_carry_beats_four_fills_and_the_hurdle()
    {
        // With funding at its neutral rate, 73 days are worth 2.19%. The bar is 4 x 0.10% + 0.50% = 0.90%.
        Assert.Equal(new Swap(Near, 1), Decide(null, [new DatedQuote(Near, 101.28m, 73m)]).Target);
        Assert.Null(Decide(null, [new DatedQuote(Near, 101.30m, 73m)]).Target);
    }

    [Fact]
    public void A_roll_needs_only_two_fills_because_the_perpetual_stays()
    {
        Swap held = new(Near, 1);
        DatedQuote next = new(Far, 101.48m, 73m);

        Assert.Equal(new Decision(new Swap(Far, 1), "roll"), Decide(held, [next], heldDays: 3m));
        Assert.Null(Decide(null, [next]).Target);
        Assert.Equal(new Decision(null, "exit:expiry"), Decide(held, [next with { Price = 101.50m }], heldDays: 3m));
    }

    [Fact]
    public void Leaves_when_the_fixed_rate_is_dearer_than_expected_funding_by_a_round_trip()
    {
        Swap held = new(Near, 1);
        Assert.Equal("hold", Decide(held, [new DatedQuote(Near, 102.58m, 73m)], heldDays: 73m).Reason);
        Assert.Equal(new Decision(null, "exit:carry"), Decide(held, [new DatedQuote(Near, 102.60m, 73m)], heldDays: 73m));
    }

    [Fact]
    public void Holds_when_the_contract_has_no_fresh_price()
    {
        Swap held = new(Near, 1);
        Assert.Equal(new Decision(held, "hold"), Decide(held, [], heldDays: 40m));
    }

    [Fact]
    public void Does_not_open_a_contract_close_to_expiry()
    {
        Assert.Null(Decide(null, [new DatedQuote(Near, 95m, 20m)]).Target);
        Assert.NotNull(Decide(null, [new DatedQuote(Near, 95m, 21m)]).Target);
    }

    [Fact]
    public void Picks_the_contract_with_the_most_expected_carry()
    {
        DatedQuote[] quotes = [new(Near, 100m, 40m), new(Far, 100m, 130m)];
        Assert.Equal(Far, Decide(null, quotes).Target!.Contract);
        Assert.Equal(Near, Decide(null, [quotes[0], quotes[1] with { Price = 104m }]).Target!.Contract);
    }

    [Fact]
    public void Pays_floating_only_when_allowed()
    {
        DatedQuote[] dear = [new(Near, 105m, 73m)];
        Assert.Null(Decide(null, dear).Target);
        SwapRule both = new(Config with { AllowPayFloating = true });
        Assert.Equal(new Swap(Near, -1), both.Decide(null, 0m, dear, Perpetual, Neutral).Target);
    }

    private static Decision Decide(Swap? held, IReadOnlyList<DatedQuote> quotes, decimal heldDays = 0m) =>
        new SwapRule(Config).Decide(held, heldDays, quotes, Perpetual, Neutral);
}
