namespace SegregatedCarry.Tests;

/// <summary>LaR sizing and hysteresis, alpha cap, transfers.</summary>
public sealed class EngineLarTests
{
    private static decimal D(string s) => Paths.Dec(s);

    /// <summary>Flat prices with a wick of +u on every perp bar: the excursion CVaR is exactly u.</summary>
    private static World Wicks(decimal u, int days = 20) => new() { Hours = days * 24, Spot = _ => 100m, Basis = _ => 0m, PerpHigh = _ => 100m * (1m + u) };

    // perp wallet 40k: the alpha cap (~59k) binds while 40/(1.25*kappa*u + MMR + fee) stays above it, LaR below
    [Theory]
    [InlineData("0.2", "1.5", false)]
    [InlineData("0.3", "1.5", false)]
    [InlineData("0.5", "1.5", true)]
    [InlineData("0.8", "1.5", true)]
    [InlineData("0.5", "1.0", false)]
    [InlineData("0.6", "1.0", true)]
    [InlineData("0.5", "0.8", false)]
    [InlineData("0.3", "3", true)]
    public void Entry_is_sized_to_the_restore_buffer(string u, string kappa, bool binds)
    {
        Outcome o = Wicks(D(u)).Run(c => c with { Kappa = D(kappa), BasisRisk = false });
        o.AssertClean();
        Ev enter = o.Parsed("enter")[0];
        decimal need = 1.25m * D(kappa) * D(u);
        Rk held = o.Risk().First(r => r.Hour > enter.Hour);
        Assert.Equal(D(u), held.CvarUp, 3);
        Assert.True(held.Buffer >= need * 0.999m, $"buffer {held.Buffer} below {need}");
        if (binds)
        {
            Assert.True(held.Buffer <= need * 1.01m, $"LaR should bind: {held.Buffer} vs {need}");
            Assert.True(held.Notional < 0.55m * held.Equity);
        }
        else
        {
            Assert.InRange(held.Notional / held.Equity, 0.57m, 0.601m);
        }

        Assert.Empty(o.Parsed("lar_trim"));
    }

    [Theory]
    [InlineData("0.30")]
    [InlineData("0.45")]
    [InlineData("0.60")]
    [InlineData("0.75")]
    public void Alpha_caps_the_entry_notional(string alpha)
    {
        Outcome o = new World { Hours = 12 * 24 }.Run(c => c with { Alpha = D(alpha), BasisRisk = false });
        o.AssertClean();
        Rk held = o.Risk().First(r => r.Notional > 0m && r.SpotQty > 0m);
        Assert.InRange(held.Notional / held.Equity, D(alpha) - 0.03m, D(alpha) * 1.002m);
    }

    // entry sized with cvar ~0 (~59k against a 40k perp wallet); a price step then thins the buffer
    [Theory]
    [InlineData("0.05")]
    [InlineData("0.20")]
    [InlineData("0.35")]
    [InlineData("0.45")]
    [InlineData("0.55")]
    [InlineData("0.60")]
    public void Trim_fires_below_kappa_and_restores_to_1_25_kappa(string step)
    {
        const decimal wick = 0.2m, kappa = 1.5m;
        // wicks of +20 % so the requirement is 0.30 and the restore level 0.375; then a permanent price step
        var world = new World
        {
            Hours = 20 * 24, Basis = _ => 0m,
            Spot = k => k < 200 ? 100m : 100m * (1m + D(step)),
            PerpHigh = k => k < 200 ? 100m * (1m + wick) : null,
        };
        Outcome o = world.Run(c => c with { BasisRisk = false });
        o.AssertClean();
        Assert.Empty(o.Result.Liquidations);
        List<Ev> trims = o.Parsed("lar_trim");
        foreach (Ev trim in trims)
        {
            Assert.True(trim.Value("buffer") < trim.Value("required"));
            Assert.InRange(trim.Value("fraction"), 0.0000001m, 1m);
        }

        // buffer just before the step ~ (40k - 0.4%) / 59k = 0.67; after a step s: (0.67 - s) / (1 + s)
        decimal before = o.Risk().Last(r => r.Hour < 200).Buffer;
        decimal s = D(step), after = (before - s) / (1m + s);
        Rk next = o.Risk().First(r => r.Hour > 200 && r.HasBuffer);
        if (after < kappa * wick * 0.98m)
        {
            Ev trim = Assert.Single(trims);
            Assert.Equal(200, trim.Hour);
            Assert.True(next.Buffer >= 1.25m * trim.Value("required") * 0.985m, $"restored only to {next.Buffer}");
            Assert.True(next.Buffer <= 1.25m * trim.Value("required") * 1.03m, $"over-trimmed to {next.Buffer}");
        }
        else if (after > kappa * wick * 1.02m)
        {
            Assert.Empty(trims);
        }
    }

    [Theory]
    [InlineData(1, "BRIDGE")]
    [InlineData(12, "BRIDGE")]
    [InlineData(24, "BRIDGE")]
    [InlineData(48, "BRIDGE")]
    [InlineData(1, "")]
    [InlineData(24, "")]
    [InlineData(48, "")]
    public void Transfers_land_after_the_delay_and_net_to_zero(int delay, string bridge)
    {
        var world = new World { Hours = 25 * 24, Spot = Paths.Ramp(200, 100, 0.6m), Basis = _ => 0m };
        Outcome o = world.Run(c => c with { TransferDelayHours = delay, BridgeVenue = bridge });
        o.AssertClean();
        List<Ev> requests = o.Parsed("transfer_request"), landed = o.Parsed("transfer_landed");
        Assert.NotEmpty(requests);
        Assert.NotEmpty(landed);
        Ev first = requests[0];
        Assert.Equal(0, first.Hour % 24);
        Assert.InRange(landed[0].Hour, first.Hour + delay, first.Hour + delay + 1);
        var charges = o.Result.ModuleCharges.ToList();
        Assert.Equal(0m, charges.Sum(c => c.Amount));
        Assert.Equal(requests.Count * (bridge.Length > 0 ? 4 : 2), charges.Count);
        // request legs execute at the venue's next instant (at most one bar later), arrival legs exactly at request + delay
        Assert.All(charges, c => Assert.Contains(requests, r => Paths.HourOf(c.Timestamp) == r.Hour + delay
            || (bridge.Length > 0 && Paths.HourOf(c.Timestamp) - r.Hour is 0 or 1)));
        Assert.Equal(first.Value("amount"), charges.Where(c => c.Amount > 0m && Paths.HourOf(c.Timestamp) == first.Hour + delay).Max(c => c.Amount));
        Assert.All(requests.Zip(requests.Skip(1)), p => Assert.True(p.Second.Hour >= p.First.Hour + delay, "two in flight"));
    }

    public static TheoryData<string, int> Swings() => new()
    {
        { "0.3", 100 }, { "0.6", 100 }, { "1.0", 200 }, { "2.0", 400 }, { "-0.3", 100 }, { "-0.6", 200 }, { "1.0", 48 },
    };

    [Theory]
    [MemberData(nameof(Swings))]
    public void Transfers_never_overdraw_and_never_break_the_lar_level(string gain, int hours)
    {
        var world = new World { Hours = 35 * 24, Spot = Paths.Ramp(200, hours, D(gain)), Basis = _ => 0m, PerpHigh = k => null };
        Outcome o = world.Run(c => c with { BasisRisk = false });
        o.AssertClean();
        Assert.All(o.Result.Accounts, a => Assert.True(a.Total >= 0m && a.Free >= -0.00000001m, $"overdrawn {a}"));
        List<Ev> requests = o.Parsed("transfer_request");
        Assert.NotEmpty(requests);
        var traded = o.Parsed("lar_trim", "enter", "upsize", "exit", "cap_reduce").Select(e => e.Hour).ToHashSet();
        foreach (Ev request in requests.Where(r => r.Detail.Contains("from=BINANCEPERP", StringComparison.Ordinal) && !traded.Contains(r.Hour)))
        {
            Rk row = o.Risk().First(r => r.Hour == request.Hour); // the row's perp equity already excludes the money leaving
            if (row.HasBuffer)
            {
                Assert.True(row.Buffer >= 1.25m * 1.5m * row.CvarUp * 0.999m, $"{row.Buffer} after transfer at {request.Hour}");
            }
        }
    }

    /// <summary>
    /// Enter calm, fall 6 % (under the transfer threshold), one +50 % perp wick (requirement rises without a trim),
    /// then fall to -20 %: the split wants ~12k back from the perp wallet, LaR lets only part of it go.
    /// </summary>
    [Theory]
    [InlineData("80")]
    [InlineData("78")]
    public void The_lar_level_caps_a_transfer_out_of_the_perp_wallet(string low)
    {
        var world = new World
        {
            Hours = 20 * 24, Basis = _ => 0m,
            Spot = k => k < 200 ? 100m : k < 330 ? 94m : D(low),
            PerpHigh = k => k == 240 ? 141m : null,
        };
        Outcome o = world.Run(c => c with { BasisRisk = false });
        o.AssertClean();
        Ev request = o.Parsed("transfer_request").First(e => e.Detail.Contains("from=BINANCEPERP", StringComparison.Ordinal));
        Assert.Equal(336, request.Hour);
        Assert.DoesNotContain(o.Parsed("lar_trim"), e => e.Hour <= request.Hour);
        Rk row = o.Risk().First(r => r.Hour == request.Hour);
        decimal wanted = (0.6m * row.Equity) - row[2]; // alpha split minus the spot wallet
        Assert.InRange(request.Value("amount"), 1m, wanted - 1_000m);
        Assert.Equal(0.5m, row.CvarUp, 3);
        Assert.InRange(row.Buffer, 1.25m * 1.5m * row.CvarUp * 0.999m, 1.25m * 1.5m * row.CvarUp * 1.001m);
    }

    [Theory]
    [InlineData("0.05", false)]
    [InlineData("0.07", false)]
    [InlineData("0.12", true)]
    [InlineData("0.30", true)]
    public void Transfers_need_a_deviation_above_the_threshold(string rally, bool transfers)
    {
        // spot wallet ~60k of 100k; a rally r of the coins moves it (0.59 r - 0.6 * 0) of E from the split
        var world = new World { Hours = 15 * 24, Spot = k => k < 200 ? 100m : 100m * (1m + D(rally)), Basis = _ => 0m };
        Outcome o = world.Run(c => c with { BasisRisk = false, TransferThreshold = 0.05m });
        o.AssertClean();
        Assert.Equal(transfers, o.Parsed("transfer_request").Count > 0);
    }

    [Fact]
    public void Without_lar_drift_is_never_trimmed()
    {
        var world = new World { Hours = 25 * 24, Spot = Paths.Ramp(200, 100, 0.5m) };
        Outcome o = world.Run(c => c with { Lar = false });
        o.AssertClean();
        Assert.Empty(o.Parsed("lar_trim"));
    }
}
