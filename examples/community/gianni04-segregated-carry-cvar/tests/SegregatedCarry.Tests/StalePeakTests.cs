namespace SegregatedCarry.Tests;

/// <summary>
/// The Grossman-Zhou peak ignores instants at which a held leg has a zero-volume or a missing bar, and the multiplier
/// is rounded to 12 places. A bar that traded and then stopped mid-hour is not covered by the rule.
/// </summary>
public sealed class StalePeakTests
{
    private const int Bad = 203; // not a sampling, decision or logging hour

    // one side of a hedged book is frozen while the other moves 30 %: equity jumps far more than 5 %, then reverts
    private static World SpotFrozen(Func<int, decimal>? spotVolume = null, Func<int, bool>? missing = null) => new()
    {
        Hours = 14 * 24, Spot = _ => 100m, Basis = k => k == Bad ? -30m : 0m,
        SpotVolume = spotVolume ?? (_ => 1m), MissingSpot = missing ?? (_ => false),
    };

    private static World PerpFrozen(Func<int, decimal>? perpVolume = null, Func<int, bool>? missing = null) => new()
    {
        Hours = 14 * 24, Spot = k => k == Bad ? 130m : 100m, Basis = k => k == Bad ? -30m : 0m,
        PerpVolume = perpVolume ?? (_ => 1m), MissingPerp = missing ?? (_ => false),
    };

    private static decimal Zero(int k) => k == Bad ? 0m : 1m;

    private static (CarryState Memory, Outcome Outcome) Run(World world, string channel)
    {
        SegregatedCarryConfig config = world.Config(channel);
        using BacktestEngine engine = world.Engine(config);
        var strategy = new SegregatedCarryStrategy(config);
        engine.AddStrategy(strategy);
        engine.AddData(world.Data());
        engine.Run();
        var outcome = new Outcome(engine.GetResult(), strategy.Events.ToList(), strategy.RiskRows.ToList(), 0m, 0m);
        return (strategy.Memory, outcome);
    }

    private static void Unmoved((CarryState Memory, Outcome Outcome) run)
    {
        decimal spike = run.Outcome.Result.EquityCurves[Currencies.USDT].Max(p => p.Equity);
        Assert.True(spike > 105_000m, $"no phantom equity: {spike}");
        Assert.True(run.Memory.Peak < 103_000m, $"peak ratcheted to {run.Memory.Peak}");
        Assert.Empty(run.Outcome.Parsed("cap_reduce"));
        Assert.All(run.Outcome.Risk().Where(r => r.Hour > Bad), r => Assert.True(r[6] > 0.9m, $"gz {r[6]} at {r.Hour}"));
    }

    [Fact]
    public void A_zero_volume_spot_bar_does_not_ratchet() => Unmoved(Run(SpotFrozen(Zero), "stale-spot"));

    [Fact]
    public void A_missing_spot_bar_does_not_ratchet() => Unmoved(Run(SpotFrozen(missing: k => k == Bad), "no-spot"));

    [Fact]
    public void A_zero_volume_perp_bar_does_not_ratchet() => Unmoved(Run(PerpFrozen(Zero), "stale-perp"));

    [Fact]
    public void A_missing_perp_bar_does_not_ratchet() => Unmoved(Run(PerpFrozen(missing: k => k == Bad), "no-perp"));

    // control: the same prints with volume ratchet the peak and Grossman-Zhou locks
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_traded_bar_ratchets(bool perpSide)
    {
        var run = Run(perpSide ? PerpFrozen() : SpotFrozen(), "traded-" + perpSide);
        Assert.Equal(run.Outcome.Result.EquityCurves[Currencies.USDT].Where(p => p.Timestamp.Value % 3_600_000_000_000L == 0).Max(p => p.Equity), run.Memory.Peak);
        Assert.True(run.Memory.Peak > 105_000m);
        Assert.NotEmpty(run.Outcome.Parsed("cap_reduce"));
        Assert.Equal(0m, run.Outcome.Risk().Single(r => r.Hour == 216)[6]);
    }

    [Fact]
    public void A_flat_book_ratchets_even_without_volume()
    {
        var world = new World { Hours = 48, SpotVolume = _ => 0m, PerpVolume = _ => 0m };
        Assert.Equal(100_000m, Run(world, "flat").Memory.Peak);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_the_held_assets_count(bool held)
    {
        // ETH has no spot bar at the bad hour; with negative funding it is never held
        var world = new World
        {
            Hours = 14 * 24, Spot = _ => 100m, Basis = k => k == Bad ? -30m : 0m,
            More = [new Coin("ETH") { Funding = _ => held ? 0.001m : -0.001m, MissingSpot = k => k == Bad }],
        };
        var run = Run(world, "two-assets-" + held);
        Assert.Equal(held, run.Memory.Peak < 103_000m);
    }

    // only one leg is held after the other expired on entry: a stale bar of the held leg alone must block the ratchet
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_lone_leg_with_a_stale_bar_does_not_ratchet(bool perpHeld)
    {
        var world = new World
        {
            Hours = 7 * 24, Basis = k => perpHeld && k == 121 ? -30m : 0m, Spot = k => !perpHeld && k == 121 ? 130m : 100m,
            SpotOpen = k => k == 121 ? (perpHeld ? 104m : 100m) : k == 122 && !perpHeld ? 100m : null,
            PerpOpen = k => k == 121 ? (perpHeld ? 100m : 97m) : k == 122 && perpHeld ? 100m : null,
            SpotVolume = k => !perpHeld && k == 121 ? 0m : 1m, PerpVolume = k => perpHeld && k == 121 ? 0m : 1m,
        };
        var run = Run(world, "lone-" + perpHeld);
        MarketKey expired = perpHeld ? world.SpotKey : world.PerpKey;
        Assert.DoesNotContain(run.Outcome.Result.Fills, f => f.MarketKey == expired && Paths.HourOf(f.EventTime) == 121);
        Assert.True(run.Outcome.Result.EquityCurves[Currencies.USDT].Max(p => p.Equity) > 105_000m);
        Assert.True(run.Memory.Peak < 103_000m, $"peak {run.Memory.Peak}");
    }

    // the volume flags are state: a restart between the bar and the dispatch must not lose them
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Restart_keeps_the_volume_flags(bool stale)
    {
        World world = SpotFrozen(stale ? Zero : null);
        Outcome straight = world.Run(), restarted = world.Run(restartFrom: 1);
        Assert.Equal(straight.Rows, restarted.Rows);
        Assert.Equal(straight.Events, restarted.Events);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Volume_flags_survive_save_and_load(bool spot, bool perp)
    {
        var world = new World();
        var saved = new CarryState { Assets = [new AssetState { SpotTraded = spot, PerpTraded = perp }] };
        var strategy = new SegregatedCarryStrategy(world.Config("flags"));
        strategy.LoadState(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(saved));
        var again = System.Text.Json.JsonSerializer.Deserialize<CarryState>(strategy.SaveState()["carry"])!;
        Assert.Equal((spot, perp), (again.Assets[0].SpotTraded, again.Assets[0].PerpTraded));
    }

    [Theory]
    [InlineData("100000")]
    [InlineData("100000.00000001")]
    [InlineData("114375.92219811")]
    [InlineData("33333.333333333333333333")]
    [InlineData("7.7777777777777777777777777")]
    [InlineData("123456.78901234567890123456")]
    public void At_the_peak_the_multiplier_is_exactly_one(string peak) =>
        Assert.Equal(1m, RiskEngine.GrossmanZhou(Paths.Dec(peak), Paths.Dec(peak), 0.05m));

    [Theory]
    [InlineData("99999.999999995", "0.999999999999")] // 1 - 1e-12 is kept
    [InlineData("99999.9999999995", "1")] // 1 - 1e-13 rounds away
    public void The_multiplier_is_rounded_to_twelve_places(string equity, string expected) =>
        Assert.Equal(Paths.Dec(expected), RiskEngine.GrossmanZhou(Paths.Dec(equity), 100_000m, 0.05m));
}
