using Sireadell.PokerRegret.Tool;

namespace Sireadell.PokerRegret.Tests;

public sealed class RegretBookTests
{
    private static void Near(decimal[] expected, IReadOnlyList<decimal> actual)
    {
        Assert.Equal(expected.Length, actual.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], actual[i], 20);
        }
    }

    internal static List<LedgerRow> Play(IEnumerable<(decimal Btc, decimal Eth)> returns, bool clip = true)
    {
        RegretBook book = new(clip);
        return [.. returns.Select((r, i) => book.Learn(i + 1, r.Btc, r.Eth))];
    }

    internal static IEnumerable<(decimal Btc, decimal Eth)> Random(int seed, int days)
    {
        Random random = new(seed);
        for (int i = 0; i < days; i++)
        {
            yield return ((decimal)(random.NextDouble() - 0.49) * 0.2m, (decimal)(random.NextDouble() - 0.49) * 0.3m);
        }
    }

    [Fact]
    public void Two_days_worked_out_by_hand()
    {
        List<LedgerRow> rows = Play([(0.10m, 0.05m), (-0.06m, 0.03m)]);

        Assert.Equal([1m, 0m, 0m], rows[0].Played);
        Assert.Equal(0m, rows[0].Book);
        Assert.Equal([0m, 0.10m, 0.05m], rows[0].Regret);
        Near([0m, 2m / 3m, 1m / 3m], rows[0].Next);

        // 2/3 of -0.06 and 1/3 of 0.03.
        Assert.Equal(-0.03m, rows[1].Book, 20);
        Near([0.03m, 0.07m, 0.11m], rows[1].Regret);
        Near([1m / 7m, 1m / 3m, 11m / 21m], rows[1].Next);
        Assert.Equal(0.0179m, rows[1].SumSquares, 20);   // 0.01 + 0.0025, then 0.0009 + 0.0009 + 0.0036
    }

    [Fact]
    public void The_clip_forgets_a_bad_year_and_the_older_rule_does_not()
    {
        // BTC loses for 20 days while cash is held, then turns.
        (decimal, decimal)[] days = [.. Enumerable.Repeat((-0.05m, 0m), 20), (0.05m, 0m)];

        Assert.True(Play(days)[^1].Next[1] > 0m);
        Assert.Equal(0m, Play(days, clip: false)[^1].Next[1]);
    }

    [Fact]
    public void The_promise_holds_over_every_pair_of_days_on_30_generated_markets()
    {
        for (int seed = 1; seed <= 30; seed++)
        {
            PromiseReport report = Promise.Verify(Play(Random(seed, 400)));

            Assert.True(report.Failures == 0, $"seed {seed}: {string.Join("; ", report.Problems)}");
            Assert.Equal(3L * 400 * 401 / 2, report.Spans);
            Assert.True(report.WorstRegret <= report.Bound);
        }
    }

    [Fact]
    public void The_promise_holds_on_a_market_that_turns_against_every_choice()
    {
        // +10 %, -10 %, ... : whoever holds what paid yesterday loses today.
        PromiseReport report = Promise.Verify(Play(Enumerable.Range(0, 1_000).Select(i => i % 2 == 0 ? (0.10m, -0.10m) : (-0.10m, 0.10m))));

        Assert.Equal(0, report.Failures);
        Assert.True(report.Made[0] < 0m);   // the promise is not one of profit
    }

    [Fact]
    public void One_changed_share_is_caught()
    {
        List<LedgerRow> rows = Play(Random(3, 200));
        IReadOnlyList<decimal> p = rows[100].Played;
        rows[100] = rows[100] with { Played = [p[0] - 0.01m, p[1] + 0.01m, p[2]] };

        Assert.True(Promise.Verify(rows).Failures > 0);
    }

    [Fact]
    public void The_span_check_itself_catches_a_rule_that_breaks_the_promise()
    {
        // A consistent ledger whose counters are too small: only the comparison of spans can see it.
        List<LedgerRow> rows = Play(Random(4, 200));
        List<LedgerRow> small = [.. rows.Select(r => r with { Regret = [.. r.Regret.Select(q => q / 2m)] })];

        PromiseReport report = Promise.Verify(small);

        Assert.True(report.Failures > 0);
        Assert.Contains(report.Problems, p => p.Contains("beat the rule", StringComparison.Ordinal));
    }

    [Fact]
    public void The_older_rule_does_not_carry_the_bound_and_the_checker_says_so()
    {
        Assert.True(Promise.Verify(Play(Random(5, 200), clip: false)).Failures > 0);
    }

    [Fact]
    public void A_ledger_row_survives_the_log()
    {
        LedgerRow row = Play(Random(6, 50))[^1];

        LedgerRow read = LedgerRow.Find("12:00:00 info: PokerRegret-001 " + LedgerRow.Marker + row.Format())!;

        Assert.Equal(row.Format(), read.Format());
        Assert.Null(LedgerRow.Find("12:00:00 info: something else"));
        Assert.Throws<FormatException>(() => LedgerRow.Parse("1|2|3"));
    }
}
