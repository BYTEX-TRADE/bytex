using Floorkeeper.Strategies.Floor;

namespace Floorkeeper.Tests.Floor;

public sealed class FloorRuleTests
{
    [Theory]
    [InlineData(1.00, 0.5, 1.1)]
    [InlineData(1.10, 0.5, 1.1)]
    [InlineData(1.25, 0.5, 0.95)]
    [InlineData(1.60, 0.5, 0.6)]
    [InlineData(2.20, 0.5, 0)]
    [InlineData(3.00, 0.5, 0)]
    [InlineData(1.25, 0.3, 0.75)]
    [InlineData(1.50, 0.3, 0.166667)]
    [InlineData(1.60, 0.3, 0)]
    [InlineData(5.00, 1.0, 1.1)]
    public void Hedge_share_matches_the_worked_examples(decimal cushion, decimal worstDrop, decimal expected) =>
        Assert.Equal(expected, FloorRule.HedgeShare(cushion, worstDrop, safetyLine: 1.10m), precision: 6);

    // The promise of the rule: hold the hedge it asks for, and any fall up to the worst drop leaves the safety line intact.
    [Fact]
    public void A_fall_up_to_worst_drop_never_crosses_the_safety_line()
    {
        Random random = new(20261223);
        for (int i = 0; i < 10_000; i++)
        {
            decimal worstDrop = Between(random, 0.05m, 1m);
            decimal safetyLine = Between(random, 1.00m, 1.30m);
            decimal cushion = Between(random, safetyLine, 5m);
            decimal fall = Between(random, 0m, worstDrop);

            decimal hedge = FloorRule.HedgeShare(cushion, worstDrop, safetyLine);
            decimal left = (cushion * (1m - fall)) + (hedge * fall);

            Assert.True(left >= safetyLine - 1e-20m, $"cushion {cushion}, worst drop {worstDrop}, safety line {safetyLine}, fall {fall}: {left} is left");
        }
    }

    [Theory]
    [InlineData("0.0021", "0.001", "0.003", "0.002")]
    [InlineData("0.002", "0.001", "0.002", "0.002")]
    [InlineData("273.4", "1", "274", "273")]
    [InlineData("0", "0.01", "0", "0")]
    public void Rounding_goes_to_the_next_step_in_the_named_direction(string value, string step, string up, string down)
    {
        Assert.Equal(Number(up), FloorRule.RoundUp(Number(value), Number(step)));
        Assert.Equal(Number(down), FloorRule.RoundDown(Number(value), Number(step)));
    }

    [Fact]
    public void Rounding_never_exceeds_one_step()
    {
        Random random = new(20261223);
        foreach (decimal step in new[] { 1m, 0.1m, 0.01m, 0.001m, 0.00001m })
        {
            for (int i = 0; i < 2_000; i++)
            {
                decimal value = Between(random, 0m, 1_000m);
                decimal up = FloorRule.RoundUp(value, step);
                decimal down = FloorRule.RoundDown(value, step);

                Assert.InRange(up - value, 0m, step);
                Assert.InRange(value - down, 0m, step);
                Assert.Equal(0m, up % step);
                Assert.Equal(0m, down % step);
            }
        }
    }

    private static decimal Between(Random random, decimal low, decimal high) => low + ((decimal)random.NextDouble() * (high - low));

    private static decimal Number(string text) => decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
}
