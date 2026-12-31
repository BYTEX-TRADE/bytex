using Xunit;

namespace Ryugi62.ClaimOnTrial.Tests;

public sealed class ClaimTestTests
{
    private const decimal Claim = 0.25m;
    private const decimal Stake = 0.25m;
    private const decimal FalseStop = 0.10m;

    [Fact]
    public void Evidence_is_the_product_worked_out_by_hand()
    {
        ClaimTest test = new(Claim, Stake, FalseStop);

        test.Add(-1m); // 1 - 0.25 * (-1.25) = 1.3125
        Assert.Equal(1.3125m, test.Evidence);

        test.Add(1m); // 1.3125 * (1 - 0.25 * 0.75) = 1.3125 * 0.8125
        Assert.Equal(1.06640625m, test.Evidence);
        Assert.Equal(2, test.Trades);
        Assert.False(test.Refuted);
    }

    [Fact]
    public void Nine_straight_losses_refute_the_claim_and_eight_do_not()
    {
        // 1.3125^8 = 8.81, 1.3125^9 = 11.56, and the limit is 10.
        ClaimTest test = new(Claim, Stake, FalseStop);
        for (int i = 0; i < 8; i++)
        {
            test.Add(-1m);
        }

        Assert.False(test.Refuted);
        test.Add(-1m);
        Assert.True(test.Refuted);

        decimal evidence = test.Evidence;
        test.Add(1m);
        Assert.True(test.Refuted);
        Assert.Equal(evidence, test.Evidence);
        Assert.Equal(9, test.Trades);
    }

    [Theory]
    [InlineData(0.625)] // The claim is exactly true: 0.625 - 0.375 = +0.25R.
    [InlineData(0.70)]
    public void A_true_claim_is_refuted_no_more_often_than_promised(double winRate)
    {
        Assert.InRange(ChanceOfRefusal(winRate, 3000), 0.0, (double)FalseStop);
    }

    [Theory]
    [InlineData(0.50, 200)]
    [InlineData(0.45, 100)]
    public void A_claim_with_nothing_behind_it_is_refuted(double winRate, int trades)
    {
        Assert.InRange(ChanceOfRefusal(winRate, trades), 0.9, 1.0);
    }

    [Fact]
    public void A_return_past_the_largest_allowed_never_makes_evidence_negative()
    {
        ClaimTest test = new(Claim, Stake, FalseStop);
        test.Add(test.LargestReturn + 1m);
        Assert.Equal(0m, test.Evidence);
    }

    [Fact]
    public void A_restart_does_not_give_the_claim_a_fresh_start()
    {
        ClaimTest before = new(Claim, Stake, FalseStop);
        for (int i = 0; i < 8; i++)
        {
            before.Add(-1m);
        }

        ClaimTest after = new(Claim, Stake, FalseStop);
        after.Load(before.Save());
        Assert.Equal(before.Evidence, after.Evidence);
        after.Add(-1m);
        Assert.True(after.Refuted);
        Assert.Equal(9, after.Trades);

        ClaimTest again = new(Claim, Stake, FalseStop);
        again.Load(after.Save());
        Assert.True(again.Refuted);
    }

    /// <summary>
    /// The exact chance, not a simulation. With trades of +1R and -1R, evidence depends only on how many of each there
    /// were, so the probability of every count is carried forward and what reaches the limit is taken out.
    /// </summary>
    private static double ChanceOfRefusal(double winRate, int trades)
    {
        double[] byWins = [1.0];
        double refused = 0;
        for (int n = 1; n <= trades; n++)
        {
            double[] next = new double[n + 1];
            for (int wins = 0; wins < n; wins++)
            {
                next[wins] += byWins[wins] * (1 - winRate);
                next[wins + 1] += byWins[wins] * winRate;
            }

            for (int wins = 0; wins <= n; wins++)
            {
                double logEvidence = (wins * Math.Log(0.8125)) + ((n - wins) * Math.Log(1.3125));
                if (logEvidence >= Math.Log(10))
                {
                    refused += next[wins];
                    next[wins] = 0;
                }
            }

            byWins = next;
        }

        return refused;
    }
}
