namespace Sireadell.OverdueTrade.Tests;

// The claim behind the budget, checked by exact recursion and not by simulation: a fair walk that starts 2 above its
// stop and 4 below its target uses, on average, 2 x 4 = 8 of squared movement before it touches one of the two.
public sealed class BudgetTests
{
    private const int Start = 2;
    private const int Top = 6;
    private const int Horizon = 600;

    /// <summary>Expected steps, squared movement and squared distance at the exit, when step n has size <paramref name="sizeOf"/>(n).</summary>
    private static (double Steps, double Movement, double SquaredDistance) Expect(Func<int, int> sizeOf)
    {
        // Worked backwards from a horizon so far off that what is left there has shrunk to nothing.
        double[] steps = new double[Top + 1];
        double[] movement = new double[Top + 1];
        double[] distance = new double[Top + 1];
        for (int n = Horizon; n >= 0; n--)
        {
            int size = sizeOf(n);
            double[] nextSteps = new double[Top + 1];
            double[] nextMovement = new double[Top + 1];
            double[] nextDistance = new double[Top + 1];
            for (int x = 1; x < Top; x++)
            {
                foreach (int to in new[] { x - size, x + size })
                {
                    bool done = to is <= 0 or >= Top;
                    nextSteps[x] += 0.5 * (1 + (done ? 0 : steps[to]));
                    nextMovement[x] += 0.5 * ((size * size) + (done ? 0 : movement[to]));
                    nextDistance[x] += 0.5 * (done ? (to - Start) * (to - Start) : distance[to]);
                }
            }

            (steps, movement, distance) = (nextSteps, nextMovement, nextDistance);
        }

        return (steps[Start], movement[Start], distance[Start]);
    }

    [Fact]
    public void A_trendless_walk_uses_stop_distance_times_target_distance()
    {
        (double steps, double movement, double distance) = Expect(_ => 1);

        Assert.Equal(8, steps, 9);
        Assert.Equal(8, movement, 9);
        Assert.Equal(8, distance, 9);   // 2/3 x 2^2 + 1/3 x 4^2
    }

    [Fact]
    public void Volatility_changes_the_time_and_not_the_movement()
    {
        // Steps twice as large take a quarter of the time. Three large steps and then small ones take
        // 1 + 1/2 (1 + 1/2 (1 + 1/2 x 8)) = 2.75. The movement is 8 in both.
        (double fastSteps, double fastMovement, _) = Expect(_ => 2);
        (double mixedSteps, double mixedMovement, _) = Expect(n => n < 3 ? 2 : 1);

        Assert.Equal(2, fastSteps, 9);
        Assert.Equal(8, fastMovement, 9);
        Assert.Equal(2.75, mixedSteps, 9);
        Assert.Equal(8, mixedMovement, 9);
    }

    [Fact]
    public void Steps_that_jump_past_a_barrier_use_more_and_by_exactly_the_squared_distance()
    {
        // Steps of 3 leave at -1 or at 8, that is 3 below or 6 above: 2/3 x 9 + 1/3 x 36 = 18.
        (double steps, double movement, double distance) = Expect(_ => 3);

        Assert.Equal(2, steps, 9);
        Assert.Equal(18, movement, 9);
        Assert.Equal(18, distance, 9);
    }

    [Fact]
    public void Looking_only_every_second_step_changes_nothing_when_the_last_leg_is_counted()
    {
        // Hourly closes see the walk now and then, while the stop and the target are watched all the time. From a
        // look at x: the walk may leave on the first step (a leg of 1) or be back at x or 2 away at the next look.
        double[] movement = new double[Top + 1];
        for (int n = 0; n < Horizon; n++)
        {
            double[] next = new double[Top + 1];
            for (int x = 1; x < Top; x++)
            {
                foreach (int first in new[] { x - 1, x + 1 })
                {
                    if (first is 0 or Top)
                    {
                        next[x] += 0.5;
                        continue;
                    }

                    foreach (int second in new[] { first - 1, first + 1 })
                    {
                        double leg = (second - x) * (second - x);
                        next[x] += 0.25 * (leg + (second is 0 or Top ? 0 : movement[second]));
                    }
                }
            }

            movement = next;
        }

        Assert.Equal(8, movement[Start], 9);
    }
}
