namespace SegregatedCarry.Tests;

/// <summary>Restart invariance, no lookahead, determinism.</summary>
public sealed class RestartTests
{
    // enter at 120, rally from 200 (trims, transfers in flight), negative funding from 500 (exit)
    private static World Eventful(int? until = null, Func<int, decimal>? spot = null) => new()
    {
        Hours = 32 * 24, DataUntil = until, Basis = k => 0.02m * (k % 3),
        Spot = spot ?? Paths.Ramp(200, 200, 1.5m),
        Funding = k => k < 500 ? 0.001m : -0.001m,
    };

    private static readonly Lazy<Outcome> Straight = new(() => Eventful().Run());

    [Fact]
    public void The_reference_world_has_entries_trims_transfers_and_an_exit()
    {
        Straight.Value.AssertClean();
        foreach (string type in new[] { "enter", "lar_trim", "transfer_request", "transfer_landed", "exit" })
        {
            Assert.NotEmpty(Straight.Value.Parsed(type));
        }

        Assert.Contains(Straight.Value.Parsed("transfer_request"), r => r.Hour == 216); // so 217..239 is in flight
    }

    // every dispatch from the given bar on is save -> wipe -> load: warm-up, flat, entry, mid-position, in flight
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(80)]
    [InlineData(119)]
    [InlineData(120)]
    [InlineData(121)]
    [InlineData(199)]
    [InlineData(216)]
    [InlineData(217)]
    [InlineData(228)]
    [InlineData(240)]
    [InlineData(400)]
    [InlineData(520)]
    [InlineData(600)]
    [InlineData(765)]
    public void Save_and_load_changes_nothing(int from)
    {
        Outcome o = Eventful().Run(restartFrom: from);
        Assert.Equal(Straight.Value.Rows, o.Rows);
        Assert.Equal(Straight.Value.Events, o.Events);
        Assert.Equal(Straight.Value.EndEquity, o.EndEquity);
        Assert.Equal(Straight.Value.Result.Fills.Select(Fill), o.Result.Fills.Select(Fill));
    }

    private static string Fill(Bytex.Backtest.FillReportRow f) =>
        FormattableString.Invariant($"{f.EventTime.Value} {f.MarketKey.Value} {f.Side} {f.LastQty.Value} {f.LastPx.Value} {f.Commission.Amount}");

    private static List<string> Before(IEnumerable<string> lines, int hour) => lines.Where(l => Paths.HourOf(l.Split(',')[0]) < hour).ToList();

    private static void SamePast(Outcome a, Outcome b, int t)
    {
        Assert.Equal(Before(a.Rows, t), Before(b.Rows, t));
        Assert.Equal(Before(a.Events, t), Before(b.Events, t));
        Assert.Equal(a.Result.Fills.Where(f => Paths.HourOf(f.EventTime) < t).Select(Fill),
            b.Result.Fills.Where(f => Paths.HourOf(f.EventTime) < t).Select(Fill));
    }

    [Theory]
    [InlineData(121)]
    [InlineData(200)]
    [InlineData(217)]
    [InlineData(233)]
    [InlineData(300)]
    [InlineData(505)]
    [InlineData(700)]
    public void Truncating_the_data_leaves_the_past_alone(int t)
    {
        Outcome cut = Eventful(until: t).Run();
        Assert.NotEmpty(Before(cut.Events, t));
        SamePast(Straight.Value, cut, t);
    }

    [Theory]
    [InlineData(121)]
    [InlineData(208)]
    [InlineData(264)]
    [InlineData(450)]
    [InlineData(400)]
    public void Perturbing_the_future_leaves_the_past_alone(int t)
    {
        Func<int, decimal> spot = Paths.Ramp(200, 200, 1.5m);
        Outcome o = Eventful(spot: k => k <= t ? spot(k) : spot(k) * (k % 2 == 0 ? 0.6m : 1.7m)).Run();
        SamePast(Straight.Value, o, t);
        Assert.NotEqual(Straight.Value.Events, o.Events);
    }

    [Theory]
    [InlineData(1, 300)]
    [InlineData(2, 455)]
    [InlineData(4, 610)]
    [InlineData(5, 777)]
    [InlineData(7, 901)]
    public void Random_worlds_truncated_keep_their_past(int seed, int t)
    {
        World full = Paths.Random(seed), source = Paths.Random(seed);
        var cut = new World
        {
            Hours = source.Hours, DataUntil = t, Spot = source.Spot, Basis = source.Basis, Funding = source.Funding,
            SpotOpen = source.SpotOpen, PerpOpen = source.PerpOpen, MissingSpot = source.MissingSpot, MissingPerp = source.MissingPerp,
        };
        SamePast(full.Run(), cut.Run(), t);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(11)]
    [InlineData(18)]
    [InlineData(34)]
    public void Two_runs_are_identical(int seed)
    {
        Outcome a = Paths.Random(seed).Run(), b = Paths.Random(seed).Run();
        Assert.NotEmpty(a.Events);
        Assert.Equal(a.Events, b.Events);
        Assert.Equal(a.Rows, b.Rows);
        Assert.Equal(a.Result.Fills.Select(Fill), b.Result.Fills.Select(Fill));
    }
}
