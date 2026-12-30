namespace SegregatedCarry.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void Tail_statistics_follow_the_documented_convention()
    {
        decimal[] x = TailStatistics.Sorted(Enumerable.Range(1, 200).Select(i => (decimal)i));
        Assert.Equal(190m, TailStatistics.ValueAtRisk(x, 0.95m));
        Assert.Equal(198m, TailStatistics.ValueAtRisk(x, 0.99m));
        Assert.Equal(199.5m, TailStatistics.ExpectedShortfall(x, 0.99m));
        // n = 150: k = ceil(148.5) = 149, mass 1.5 = x(150) + 0.5 * x(149)
        decimal[] y = TailStatistics.Sorted(Enumerable.Range(1, 150).Select(i => (decimal)i));
        Assert.Equal((150m + (0.5m * 149m)) / 1.5m, TailStatistics.ExpectedShortfall(y, 0.99m));
    }

    [Fact]
    public void Trim_fraction_solves_for_the_restore_level()
    {
        decimal f = RiskEngine.LarTrimFraction(walletEquity: 20m, maintenance: 0.4m, notional: 100m, restore: 0.3m, feeRate: 0.0007m);
        Assert.InRange(RiskEngine.Buffer(20m - (f * 100m * 0.0007m), 0.4m * (1m - f), 100m * (1m - f)), 0.2999999m, 0.3000001m);
    }

    [Fact]
    public void Steady_funding_earns_and_ends_flat()
    {
        Outcome o = new World().Run();
        o.AssertClean();
        Assert.Single(o.Of("enter"));
        Assert.Empty(o.Result.Liquidations);
        Assert.True(o.Result.Funding.Count > 10);
        Assert.True(o.EndEquity > 100_000m, $"end {o.EndEquity}");
    }

    [Theory]
    [InlineData("BRIDGE")]
    [InlineData("")]
    public void Rally_of_200_percent_trims_and_transfers_without_liquidation(string bridge)
    {
        var world = new World { Spot = k => k < 200 ? 100m + (0.05m * (k % 5)) : 100m + (200m * Math.Min(k - 200, 400) / 400m) };
        Outcome o = world.Run(c => c with { BridgeVenue = bridge });
        o.AssertClean();
        Assert.Empty(o.Result.Liquidations);
        Assert.NotEmpty(o.Of("lar_trim"));
        Assert.NotEmpty(o.Of("transfer_request"));
        Assert.NotEmpty(o.Of("transfer_landed"));
        Assert.NotEmpty(o.Result.ModuleCharges);
    }

    [Fact]
    public void Crash_with_negative_funding_exits()
    {
        var world = new World
        {
            Spot = k => k < 300 ? 100m + (0.05m * (k % 5)) : 100m - (40m * Math.Min(k - 300, 100) / 100m),
            Funding = k => k < 300 ? 0.001m : -0.001m,
        };
        Outcome o = world.Run();
        o.AssertClean();
        Assert.NotEmpty(o.Of("exit"));
        Assert.Empty(o.Result.Liquidations);
    }

    [Fact]
    public void Missing_spot_bar_on_entry_and_exit_is_repaired()
    {
        // First decision is at hour 120 (5 days), filled by bar 121; flatten is decided at Hours - 3.
        var world = new World { MissingSpot = k => k is 121 or 718 };
        Outcome o = world.Run();
        o.AssertClean();
        Assert.NotEmpty(o.Of("cancel_missing_bar"));
        Assert.NotEmpty(o.Of("repair"));
    }

    [Fact]
    public void Expired_leg_is_repaired()
    {
        var world = new World { SpotOpen = k => k == 121 ? 103m : null };
        Outcome o = world.Run();
        o.AssertClean();
        Assert.NotEmpty(o.Of("expired"));
        Assert.NotEmpty(o.Of("repair"));
    }

    [Fact]
    public void Liquidation_with_lar_off_sells_the_orphan_spot_and_waits_a_day()
    {
        decimal high = Wicks.Marginal(200); // short of bankruptcy, so the wallet is refilled
        var world = new World { PerpHigh = k => k == 200 ? high : null };
        Outcome o = world.Run(Wicks.Naked);
        o.AssertClean();
        Assert.Single(o.Result.Liquidations);
        Assert.NotEmpty(o.Of("liquidation"));
        Assert.NotEmpty(o.Of("repair"));
        string next = o.Of("enter").Skip(1).First();
        Assert.True(string.CompareOrdinal(next[..20], World.Iso(224)) >= 0, next);
    }

    [Fact]
    public void Save_and_load_mid_position_changes_nothing()
    {
        var world = new World { Spot = k => k < 200 ? 100m + (0.05m * (k % 5)) : 100m + (200m * Math.Min(k - 200, 400) / 400m) };
        Outcome straight = world.Run();
        Outcome restarted = world.Run(restartFrom: 150);
        restarted.AssertClean();
        Assert.Equal(straight.Rows, restarted.Rows);
        Assert.Equal(straight.Events, restarted.Events);
        Assert.Equal(straight.EndEquity, restarted.EndEquity);
    }

    [Fact]
    public void Unified_venue_runs_clean()
    {
        var world = new World { Unified = true };
        Outcome o = world.Run();
        o.AssertClean();
        Assert.NotEmpty(o.Of("enter"));
        Assert.Empty(o.Result.Liquidations);
        Assert.Empty(o.Of("transfer_request"));
    }

    [Fact]
    public void Six_year_hourly_run_finishes_in_minutes()
    {
        var world = new World { Hours = 6 * 365 * 24, Spot = k => 100m + (0.01m * (k % 97)) };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Outcome o = world.Run();
        o.AssertClean();
        Assert.True(clock.Elapsed < TimeSpan.FromMinutes(5), clock.Elapsed.ToString());
        Console.WriteLine($"six years, one asset: {clock.Elapsed}");
    }

    /// <summary>Sends one buy far beyond the spot cash and one sell far beyond the perp margin.</summary>
    private sealed class Oversized(World world) : Bytex.Core.Trading.Strategy(new Bytex.Core.Trading.StrategyConfig { StrategyId = new StrategyId("Big-001") })
    {
        private bool _sent;

        protected override void OnStart() => SubscribeBars(World.Series(world.PerpKey));

        protected override void OnBar(Bar bar)
        {
            if (_sent)
            {
                return;
            }

            _sent = true;
            SubmitOrder(OrderFactory.Limit(world.SpotKey, OrderSide.Buy, new Quantity(1_000m, 3), new Price(101m, 2), TimeInForce.AtTheOpen));
            SubmitOrder(OrderFactory.Limit(world.PerpKey, OrderSide.Sell, new Quantity(100_000m, 3), new Price(99m, 2), TimeInForce.AtTheOpen));
        }
    }

    [Fact]
    public void Engine_pre_trade_checks_are_active_on_both_venues()
    {
        var world = new World { Hours = 4 };
        using BacktestEngine engine = world.Engine(world.Config("oversized"));
        engine.AddStrategy(new Oversized(world));
        engine.AddData(world.Data());
        engine.Run();
        var orders = engine.GetResult().Orders;
        Assert.Equal(2, orders.Count);
        Assert.All(orders, o => Assert.Equal(OrderStatus.Denied, o.Status));
    }

    private static Coin Eth(Func<int, decimal>? funding = null) => new("ETH", 20m) { Funding = funding };

    private static Coin Sol => new("SOL", 0.2m, 0);

    private static readonly Func<int, decimal> Calm = k => 100m + (0.05m * (k % 5));

    [Fact]
    public void Price_drift_above_alpha_is_never_cap_reduced()
    {
        var world = new World { Spot = k => k < 200 ? Calm(k) : 100m + (60m * Math.Min(k - 200, 400) / 400m) };
        Outcome o = world.Run(c => c with { Lar = false, BasisRisk = false });
        o.AssertClean();
        Assert.Empty(o.Of("cap_reduce"));
    }

    [Fact]
    public void A_drawdown_is_cap_reduced_by_grossman_zhou()
    {
        var world = new World { Basis = k => k < 300 ? 0.02m * (k % 3) : 3m };
        Outcome o = world.Run(c => c with { Lar = false, BasisRisk = false });
        o.AssertClean();
        Assert.NotEmpty(o.Of("cap_reduce"));
    }

    [Fact]
    public void A_noisy_basis_is_cap_reduced_by_basis_at_risk()
    {
        var world = new World { Basis = k => k < 300 ? 0.02m * (k % 3) : (k / 24) % 2 == 0 ? 1.5m : -1.5m };
        Outcome o = world.Run(c => c with { Lar = false, Gz = false });
        o.AssertClean();
        Assert.NotEmpty(o.Of("cap_reduce"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Two_assets_enter_the_same_instant_on_shared_cash(bool unified)
    {
        Outcome o = new World { Unified = unified, More = [Eth()] }.Run();
        o.AssertClean();
        Assert.Equal(2, o.Of("enter").Count(e => e.StartsWith(World.Iso(120)[..16], StringComparison.Ordinal)));
    }

    [Fact]
    public void Three_assets_rally_is_trimmed_pro_rata_without_liquidation()
    {
        var world = new World { More = [Eth(), Sol], Spot = k => k < 200 ? Calm(k) : 100m + (200m * Math.Min(k - 200, 400) / 400m) };
        Outcome o = world.Run(c => c with { Weights = "equal" });
        o.AssertClean();
        Assert.Empty(o.Result.Liquidations);
        Assert.Equal(3, o.Of("enter").Select(e => e.Split(',')[2]).Distinct().Count());
        Assert.Equal(3, o.Of("lar_trim").Select(e => e.Split(',')[2]).Distinct().Count());
    }

    [Fact]
    public void One_asset_exits_while_the_other_stays()
    {
        Outcome o = new World { More = [Eth(k => k < 300 ? 0.001m : -0.001m)] }.Run();
        o.AssertClean();
        Assert.All(o.Of("exit"), e => Assert.Equal("ETH", e.Split(',')[2]));
        Assert.NotEmpty(o.Of("exit"));
        Assert.Contains(o.Of("flatten"), e => e.Split(',')[2] == "BTC");
    }

    [Fact]
    public void A_missing_bar_on_one_asset_leaves_the_other_alone()
    {
        Outcome o = new World { More = [new Coin("ETH", 20m) { MissingSpot = k => k == 121 }] }.Run();
        o.AssertClean();
        Assert.NotEmpty(o.Of("repair"));
        Assert.All(o.Of("repair").Concat(o.Of("cancel_missing_bar")), e => Assert.Equal("ETH", e.Split(',')[2]));
    }

    [Fact]
    public void Six_year_three_asset_run_finishes_in_minutes()
    {
        var world = new World { Hours = 6 * 365 * 24, More = [Eth(), Sol], Spot = k => 100m + (0.01m * (k % 97)) };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Outcome o = world.Run();
        o.AssertClean();
        Assert.True(clock.Elapsed < TimeSpan.FromMinutes(5), clock.Elapsed.ToString());
        Console.WriteLine($"six years, three assets: {clock.Elapsed}");
    }
}
