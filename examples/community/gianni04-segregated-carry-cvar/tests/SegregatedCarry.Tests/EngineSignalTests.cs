using System.Globalization;

namespace SegregatedCarry.Tests;

/// <summary>Entry hurdle, carry exit, deadband, Grossman-Zhou, Basis-at-Risk, gates, funding intervals.</summary>
public sealed class EngineSignalTests
{
    private static decimal D(string s) => Paths.Dec(s);

    // cost = 2 * (0.0009 + 0.0006) = 0.003; L = 7 days of 3 settlements, so phi = 3 * rate exactly.
    [Theory]
    [InlineData(10, "1", "0.0001", "0", false)]      // phi*H = 0.003 == c: not strictly above
    [InlineData(10, "1", "0.00010001", "0", true)]
    [InlineData(10, "1", "0.00009999", "0", false)]
    [InlineData(20, "1", "0.00005", "0", false)]
    [InlineData(20, "1", "0.00005001", "0", true)]
    [InlineData(10, "2", "0.0002", "0", false)]      // m doubles the hurdle
    [InlineData(10, "2", "0.00020001", "0", true)]
    [InlineData(10, "1", "0.00005", "0.15", false)]  // half carry, half basis: 0.0015 + 0.0015
    [InlineData(10, "1", "0.00005", "0.16", true)]
    [InlineData(10, "1", "0.0001", "-0.01", false)]  // negative basis raises the bar
    [InlineData(10, "1", "0.0002", "-0.29", true)]
    [InlineData(10, "1", "0.0002", "-0.31", false)]
    [InlineData(10, "1", "0", "1", false)]           // basis alone never enters without carry
    [InlineData(10, "1", "-0.0001", "1", false)]
    [InlineData(10, "0", "0.000001", "-1", true)]    // m = 0: phi > 0 is enough
    [InlineData(10, "0", "0", "1", false)]
    public void Entry_hurdle(int horizon, string multiple, string rate, string basis, bool enters)
    {
        var world = new World { Hours = 12 * 24, Spot = _ => 100m, Basis = _ => D(basis), Funding = _ => D(rate) };
        Outcome o = world.Run(c => c with
        {
            MinHistoryDays = 8, HorizonDays = horizon, EntryMultiple = D(multiple), SpotTakerFee = 0.0009m, PerpTakerFee = 0.0006m,
        });
        o.AssertClean();
        Assert.Equal(enters, o.Parsed("enter").Count > 0);
        if (enters)
        {
            Ev first = o.Parsed("enter")[0];
            Assert.Equal(8 * 24, first.Hour);
            Assert.Equal(3m * D(rate), first.Value("phi"));
        }
    }

    [Theory]
    [InlineData("-0.0002", true)]
    [InlineData("-0.000001", true)]
    [InlineData("0", false)]
    [InlineData("0.000001", false)]
    public void Exit_only_when_the_average_funding_turns_negative(string later, bool exits)
    {
        var world = new World { Hours = 30 * 24, Spot = _ => 100m, Basis = _ => 0m, Funding = k => k <= 240 ? 0.001m : D(later) };
        Outcome o = world.Run(c => c with { Gz = false });
        o.AssertClean();
        Assert.Equal(exits, o.Parsed("exit").Count > 0);
        if (exits)
        {
            Ev exit = o.Parsed("exit")[0];
            Assert.True(exit.Value("phi") < 0m);
            Assert.InRange(exit.Hour, 241, 240 + (7 * 24)); // only once the 7-day average has crossed zero
            Assert.Equal(0, exit.Hour % 8);
            Assert.Single(o.Parsed("exit"));
        }
    }

    // entry ~59k of 100k; a drop of d leaves 59k*(1-d), the target stays ~60k: upsized only if the gap exceeds deadband*E
    [Theory]
    [InlineData("0.03", "0.10", false)]
    [InlineData("0.10", "0.10", false)]
    [InlineData("0.30", "0.10", true)]
    [InlineData("0.45", "0.10", true)]
    [InlineData("0.10", "0.02", true)]
    [InlineData("0.30", "0.50", false)]
    [InlineData("0.45", "0.90", false)]
    public void Deadband_gates_upsizing(string drop, string deadband, bool upsizes)
    {
        var world = new World { Hours = 25 * 24, Spot = k => k < 200 ? 100m : 100m * (1m - D(drop)), Basis = _ => 0m };
        Outcome o = world.Run(c => c with { Deadband = D(deadband), BasisRisk = false, TransferThreshold = 0.001m });
        o.AssertClean();
        Assert.Equal(upsizes, o.Parsed("upsize").Count > 0);
    }

    // a basis jump of j on 100 costs about 0.59 j % of equity: GZ multiplier 1 - 0.59j/5, cut = (1 - gz) * 60 % of E
    [Theory]
    [InlineData("0.5", false, false)]
    [InlineData("1", false, false)]
    [InlineData("2", true, false)]
    [InlineData("4", true, false)]
    [InlineData("10", true, true)]
    [InlineData("20", true, true)]
    public void Grossman_zhou_acts_through_the_deadband_and_locks_at_zero(string jump, bool cuts, bool all)
    {
        var world = new World { Hours = 30 * 24, Spot = _ => 100m, Basis = k => k < 250 ? 0m : D(jump) };
        Outcome o = world.Run(c => c with { Lar = false, BasisRisk = false });
        o.AssertClean();
        List<Ev> cut = o.Parsed("cap_reduce");
        Assert.Equal(cuts, cut.Count > 0);
        if (cuts)
        {
            Assert.True(cut[0].Value("gz") < 1m);
            Assert.Equal(all, cut[0].Value("gz") == 0m);
        }

        if (all)
        {
            Assert.DoesNotContain(o.Parsed("enter", "upsize"), e => e.Hour >= 250); // the cash lock is permanent
            Assert.Equal(0m, o.Risk()[^1].SpotQty);
        }
    }

    [Theory]
    [InlineData("10")]
    [InlineData("4")]
    public void Without_gz_the_same_loss_cuts_nothing(string jump)
    {
        var world = new World { Hours = 30 * 24, Spot = _ => 100m, Basis = k => k < 250 ? 0m : D(jump) };
        Outcome o = world.Run(c => c with { Lar = false, BasisRisk = false, Gz = false });
        o.AssertClean();
        Assert.Empty(o.Parsed("cap_reduce"));
    }

    // alternating daily basis of +-b: unit CVaR99 of the hedged day is about 2b %, so the cap is about 0.5/b of equity
    [Theory]
    [InlineData("0.3", false)]
    [InlineData("1", true)]
    [InlineData("1.5", true)]
    [InlineData("3", true)]
    public void Basis_at_risk_caps_the_entry(string amplitude, bool binds)
    {
        decimal b = D(amplitude);
        var world = new World { Hours = 14 * 24, Spot = _ => 100m, Basis = k => (k / 24) % 2 == 0 ? b : -b, Funding = _ => 0.0002m };
        Outcome o = world.Run(c => c with { EntryMultiple = 0m, Gz = false, MinHistoryDays = 8, Lar = false });
        o.AssertClean();
        Ev enter = o.Parsed("enter")[0];
        decimal notional = D(enter.Detail.Split(' ')[0][4..]) * 100m, equity = enter.Value("equity"), cap = enter.Value("cap");
        Assert.True(notional <= cap * 1.000001m, $"{notional} > {cap}");
        Assert.Equal(binds, cap < 0.6m * equity);
        Rk row = o.Risk().First(r => r.Hour == enter.Hour);
        Assert.True(row[12] <= 0.01m * equity * 1.001m, $"CVaR99 {row[12]} above 1 % of {equity}");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(60)]
    public void Nothing_trades_before_the_history_requirement(int days)
    {
        var world = new World { Hours = (days + 6) * 24 };
        Outcome o = world.Run(c => c with { MinHistoryDays = days });
        o.AssertClean();
        // the first 3-day excursion sample (started hour 8) only completes at hour 80: before that LaR has no estimate
        Assert.Equal(Math.Max(days * 24, 80), o.Parsed("enter")[0].Hour);
        Assert.Equal(days * 24, o.Risk()[0].Hour);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(240)]
    [InlineData(243)]
    [InlineData(400)]
    public void Nothing_trades_before_trading_start(int start)
    {
        var world = new World { Hours = 22 * 24 };
        Outcome o = world.Run(c => c with { TradingStart = World.Iso(start) });
        o.AssertClean();
        Assert.All(o.Parsed("enter", "upsize", "transfer_request"), e => Assert.True(e.Hour >= start));
        Assert.Equal((start + 7) / 8 * 8, o.Parsed("enter")[0].Hour);
        Assert.All(o.Result.Fills, f => Assert.True(Paths.HourOf(f.EventTime) >= start));
        Assert.All(o.Risk(), r => Assert.True(r.Hour >= start));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void The_funding_interval_does_not_change_phi_per_day(int interval)
    {
        const decimal daily = 0.0024m;
        var world = new World { Hours = 20 * 24, Spot = _ => 100m, FundingHours = interval, Funding = _ => daily * interval / 24m };
        Outcome o = world.Run(c => c with { MinHistoryDays = 8 });
        o.AssertClean();
        Ev enter = Assert.Single(o.Parsed("enter"));
        Assert.Equal((8 * 24, daily), (enter.Hour, enter.Value("phi")));
        Assert.All(o.Risk(), r => Assert.Equal(daily, r[15 + 5]));
        Assert.All(o.Risk(), r => Assert.Equal(daily, r[15 + 7]));
        Assert.Equal((19 - 8) * 24 / interval, o.Result.Funding.Count(f => Paths.HourOf(f.Timestamp) > 8 * 24 && Paths.HourOf(f.Timestamp) <= 19 * 24));
    }
}
