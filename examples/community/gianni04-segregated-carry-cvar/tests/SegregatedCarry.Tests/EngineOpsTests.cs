namespace SegregatedCarry.Tests;

/// <summary>Missing bars, expired legs, repairs, liquidation and cooldown, flatten, unified mode, restored transfers.</summary>
public sealed class EngineOpsTests
{
    // entry is decided at bar 120 (5 days) and filled on bar 121; flatten is decided at Hours - 3 = 717 and filled on 718
    [Theory]
    [InlineData(120, true)]
    [InlineData(121, true)]
    [InlineData(121, false)]
    [InlineData(122, true)]
    [InlineData(300, true)]
    [InlineData(300, false)]
    [InlineData(304, true)]
    [InlineData(717, true)]
    [InlineData(717, false)]
    [InlineData(718, true)]
    [InlineData(718, false)]
    public void A_missing_bar_on_either_leg_ends_clean(int bar, bool spot)
    {
        var world = new World { MissingSpot = k => spot && k == bar, MissingPerp = k => !spot && k == bar };
        Outcome o = world.Run();
        o.AssertClean();
        Assert.Empty(o.Result.Liquidations);
        Assert.NotEmpty(o.Parsed("enter"));
        if (bar is 121 or 718)
        {
            Assert.NotEmpty(o.Parsed("repair", "cancel_missing_bar"));
        }

        if (bar is 120)
        {
            Assert.DoesNotContain(o.Parsed("enter"), e => e.Hour == 120); // no decision on a stale leg
        }
    }

    [Theory]
    [InlineData("1.015", true)]
    [InlineData("1.03", true)]
    [InlineData("1.20", true)]
    [InlineData("0.985", false)]
    [InlineData("0.97", false)]
    [InlineData("0.80", false)]
    public void A_gap_outside_the_entry_band_expires_one_leg_and_is_repaired(string gap, bool spot)
    {
        // a buy limit 1 % above the last close cannot fill above it, a sell limit 1 % below cannot fill below it
        decimal g = Paths.Dec(gap);
        var world = new World
        {
            SpotOpen = k => spot && k == 121 ? decimal.Round(Paths.Calm(120) * g, 2) : null,
            PerpOpen = k => !spot && k == 121 ? decimal.Round(Paths.Calm(120) * g, 2) : null,
        };
        Outcome o = world.Run();
        o.AssertClean();
        Assert.NotEmpty(o.Parsed("expired"));
        Ev repair = o.Parsed("repair")[0];
        Assert.Equal(121, repair.Hour);
        Assert.StartsWith(spot ? "buy perp" : "sell spot", repair.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(170)]
    [InlineData(200)]
    [InlineData(207)]
    [InlineData(211)]
    [InlineData(400)]
    public void Liquidation_sells_the_orphan_spot_next_bar_and_cools_down_24h(int bar)
    {
        decimal high = Wicks.Marginal(bar);
        var world = new World { PerpHigh = k => k == bar ? high : null };
        Outcome o = world.Run(Wicks.Naked);
        o.AssertClean();
        Assert.Single(o.Result.Liquidations);
        Ev liquidation = o.Parsed("liquidation")[0], repair = o.Parsed("repair").First(e => e.Hour >= liquidation.Hour);
        Assert.InRange(repair.Hour - liquidation.Hour, 0, 1);
        Assert.StartsWith("sell spot", repair.Detail, StringComparison.Ordinal);
        Assert.True(o.Risk().First(r => r.Hour > liquidation.Hour)[3] > 0m, "meant to keep a positive perp wallet");
        Ev again = o.Parsed("enter").First(e => e.Hour > liquidation.Hour);
        Assert.InRange(again.Hour - liquidation.Hour, 24, 24 + 8 + 24); // next decision after the cooldown (or after cash returns)
        Assert.Equal(0, again.Hour % 8);
    }

    // Deficit after the liquidation ~ 59.3k * (wick - 1) - 40.5k; the rebalancing could send ~24k + 0.6 * deficit (at most the
    // ~59.9k of spot cash). From about x2.7 the wallet would still be bankrupt after receiving it: nothing is sent.
    [Theory]
    [InlineData(170, "2.9")]
    [InlineData(200, "3")]
    [InlineData(211, "4")]
    [InlineData(400, "4")]
    public void A_wallet_that_would_stay_bankrupt_is_never_refilled(int bar, string wick)
    {
        var world = new World { PerpHigh = k => k == bar ? 100m * Paths.Dec(wick) : null };
        Outcome o = world.Run(Wicks.Naked);
        o.AssertClean();
        Assert.Single(o.Result.Liquidations);
        Assert.NotEmpty(o.Parsed("repair"));
        Assert.DoesNotContain(o.Parsed("transfer_request"), e => e.Hour > bar && e.Detail.Contains("to=BINANCEPERP", StringComparison.Ordinal));
        Assert.DoesNotContain(o.Parsed("enter"), e => e.Hour > bar);
        Assert.True(o.Risk()[^1][3] < 0m);
        Assert.True(o.Risk()[^1][2] > 55_000m, "the spot custodian keeps its money");
    }

    [Theory]
    [InlineData(170, "2.5")]
    [InlineData(200, "1.8")]
    [InlineData(211, "2.2")]
    [InlineData(400, "2.0")]
    public void A_deficit_smaller_than_the_transfer_is_refilled(int bar, string wick)
    {
        var world = new World { PerpHigh = k => k == bar ? 100m * Paths.Dec(wick) : null };
        Outcome o = world.Run(Wicks.Naked);
        o.AssertClean();
        Assert.Single(o.Result.Liquidations);
        Ev request = o.Parsed("transfer_request").First(e => e.Hour > bar);
        Assert.Contains("to=BINANCEPERP", request.Detail, StringComparison.Ordinal);
        decimal deficit = -o.Risk().Last(r => r.Hour > bar && r.Hour <= request.Hour)[3];
        Assert.InRange(deficit, 1m, request.Value("amount") - 1m);
        Assert.NotEmpty(o.Parsed("enter").Where(e => e.Hour >= bar + 24));
        Assert.True(o.Risk()[^1][3] > 0m);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(24)]
    [InlineData(72)]
    [InlineData(150)]
    public void The_cooldown_length_is_honoured(int hours)
    {
        decimal high = Wicks.Marginal(200);
        var world = new World { PerpHigh = k => k == 200 ? high : null };
        Outcome o = world.Run(c => Wicks.Naked(c) with { CooldownHours = hours, TransferDelayHours = 1 });
        o.AssertClean();
        Ev liquidation = o.Parsed("liquidation")[0];
        Ev again = o.Parsed("enter").First(e => e.Hour > liquidation.Hour);
        Assert.True(again.Hour - liquidation.Hour >= hours, $"{again.Hour} after {liquidation.Hour}");
    }

    public static TheoryData<string> Scenarios() => new("calm", "rally", "crash", "negative", "gaps", "noisyBasis");

    private static World Scenario(string name, bool unified, int assets) => new()
    {
        Unified = unified,
        More = assets == 1 ? [] : [new Coin("ETH", 20m), new Coin("SOL", 0.2m, 0)],
        Spot = name switch
        {
            "rally" => Paths.Ramp(200, 300, 1.5m),
            "crash" => Paths.Ramp(200, 100, -0.5m),
            _ => Paths.Calm,
        },
        Funding = name == "negative" ? k => k < 300 ? 0.001m : -0.001m : _ => 0.001m,
        SpotOpen = k => name == "gaps" && k % 8 == 1 && k % 3 == 0 ? Paths.Calm(k - 1) * 1.04m : null,
        Basis = name == "noisyBasis" ? k => k < 250 ? 0m : (k / 24) % 2 == 0 ? 1m : -1m : k => 0.02m * (k % 3),
    };

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Flatten_leaves_nothing_single_asset(string name) => Flat(Scenario(name, unified: false, 1));

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Flatten_leaves_nothing_three_assets(string name) => Flat(Scenario(name, unified: false, 3));

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Unified_mode_runs_clean_without_transfers(string name)
    {
        Outcome o = Flat(Scenario(name, unified: true, 1));
        Assert.Empty(o.Parsed("transfer_request"));
        Assert.Empty(o.Result.ModuleCharges);
        Assert.Empty(o.Result.Liquidations);
    }

    private static Outcome Flat(World world)
    {
        Outcome o = world.Run();
        o.AssertClean();
        Assert.NotEmpty(o.Parsed("enter"));
        Assert.DoesNotContain(o.Parsed("enter", "upsize"), e => e.Hour >= world.Hours - 3);
        Assert.All(o.Result.Fills, f => Assert.True(Paths.HourOf(f.EventTime) <= world.Hours));
        return o;
    }

    [Theory]
    [InlineData(30, "BINANCEPERP")]
    [InlineData(31, "BINANCESPOT")]
    public void A_restored_transfer_in_flight_is_re_armed_on_start(int due, string venue)
    {
        var world = new World { Hours = 48 };
        SegregatedCarryConfig config = world.Config($"restored-{due}");
        var saved = new CarryState { Assets = [new AssetState()] };
        saved.Legs.Add(new CashLeg { Venue = venue, Amount = 1234.56m, Due = World.At(due).Value + 1_000_000_000L });
        var strategy = new SegregatedCarryStrategy(config with { TradingStart = World.Iso(47) });
        strategy.LoadState(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(saved));
        using BacktestEngine engine = world.Engine(config);
        engine.AddStrategy(strategy);
        engine.AddData(world.Data());
        engine.Run();
        var charge = Assert.Single(engine.GetResult().ModuleCharges);
        Assert.Equal((1234.56m, due), (charge.Amount, Paths.HourOf(charge.Timestamp)));
    }

    [Fact]
    public void State_round_trips_byte_for_byte_with_full_decimal_precision()
    {
        var world = new World();
        var state = new CarryState { FirstStamp = 1, Stamp = 2, Peak = 100_000.123456789012345678901234m };
        state.Assets.Add(new AssetState
        {
            SpotClose = 0.0000000000000000000000000001m, PerpClose = decimal.MaxValue, CooldownUntil = long.MaxValue,
            Funding = [new Point { T = 3, V = -0.000012345678901234567890123m }],
            Marks = [new Mark { T = 4, Spot = 1.10m, Perp = 2.200m }],
            Returns = [new Point { T = 5, V = 1m / 3m }],
            Pending = [new Excursion { T = 6, Close = 7.7m, High = 8.8m }],
            Excursions = [new Point { T = 9, V = 2m / 7m }],
            Working = ["O-1"],
        });
        state.Legs.Add(new CashLeg { Venue = "BRIDGE", Amount = -0.01m, Due = 10, Done = true });
        state.RiskRows.Add("a,b");
        state.EventRows.Add("c;d");
        byte[] bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(state);

        var strategy = new SegregatedCarryStrategy(world.Config("precision"));
        strategy.LoadState(bytes);
        Assert.Equal(state.Peak, strategy.Memory.Peak);
        Assert.Equal(1m / 3m, strategy.Memory.Assets[0].Returns[0].V);
        Assert.Equal(decimal.MaxValue, strategy.Memory.Assets[0].PerpClose);
        Assert.Equal(bytes, strategy.SaveState()["carry"]);
    }

    [Fact]
    public void A_state_for_another_universe_is_refused()
    {
        var strategy = new SegregatedCarryStrategy(new World().Config("universe"));
        byte[] two = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new CarryState { Assets = [new(), new()] });
        Assert.ThrowsAny<Exception>(() => strategy.LoadState(two));
    }
}
