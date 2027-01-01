namespace SegregatedCarry.Tests;

/// <summary>Behaviour that mutation testing showed no other test pins down.</summary>
public sealed class MutationGapTests
{
    private static (CarryState Memory, BacktestResult Result) Run(World world, string channel, Func<SegregatedCarryConfig, SegregatedCarryConfig> change)
    {
        SegregatedCarryConfig config = change(world.Config(channel));
        using BacktestEngine engine = world.Engine(config);
        var strategy = new SegregatedCarryStrategy(config);
        engine.AddStrategy(strategy);
        engine.AddData(world.Data());
        engine.Run();
        return (strategy.Memory, engine.GetResult());
    }

    // the sample started at bar 8 covers exactly the highs of bars 9..80
    [Theory]
    [InlineData(9, true)]
    [InlineData(80, true)]
    [InlineData(81, false)]
    public void An_excursion_covers_the_three_days_after_its_start(int wick, bool counted)
    {
        var world = new World { Hours = 8 * 24, Spot = _ => 100m, Basis = _ => 0m, PerpHigh = k => k == wick ? 150m : null };
        CarryState memory = Run(world, "excursion-" + wick, c => c with { MinHistoryDays = 100, FlattenAt = "" }).Memory;
        Point first = memory.Assets[0].Excursions[0];
        Assert.Equal(World.At(8).Value, first.T);
        Assert.Equal(counted ? 0.5m : 0.0001m, first.V);
        // the last dispatch is at bar 184; complete as soon as its three days are over: starts 8, 16, ..., 112
        Assert.Equal(Enumerable.Range(1, 14).Select(i => World.At(8 * i).Value), memory.Assets[0].Excursions.Select(e => e.T));
    }

    [Fact]
    public void Samples_older_than_the_risk_window_are_dropped()
    {
        var world = new World { Hours = 30 * 24 };
        CarryState memory = Run(world, "window", c => c with { RiskWindowDays = 10, MinHistoryDays = 100, FlattenAt = "" }).Memory;
        // last sample at bar 712: kept starts are strictly after 712 - 240 = 472
        Assert.Equal(Enumerable.Range(60, 30).Select(i => World.At(8 * i).Value), memory.Assets[0].Returns.Select(r => r.T));
        Assert.Equal(Enumerable.Range(60, 21).Select(i => World.At(8 * i).Value), memory.Assets[0].Excursions.Select(e => e.T));
    }

    [Fact]
    public void The_short_is_exposed_to_the_high_of_its_own_entry_bar()
    {
        var world = new World { PerpHigh = k => k == 121 ? 400m : null };
        Outcome o = world.Run(Wicks.Naked);
        Assert.Equal(121, Paths.HourOf(Assert.Single(o.Result.Liquidations).Timestamp));
    }

    // the spot leg expires on entry and the perp market then stops printing: unmatched from 121 until the buy-back fills
    [Fact]
    public void Unmatched_quantity_and_duration_are_reported()
    {
        var world = new World { SpotOpen = k => k == 121 ? 104m : null, MissingPerp = k => k is >= 122 and <= 126 };
        string path = Path.Combine(Directory.CreateTempSubdirectory("carry-unmatched-").FullName, "events.csv");
        Outcome o = world.Run(c => c with { EventLogPath = path });
        var fills = o.Result.Fills.Where(f => Paths.HourOf(f.EventTime) is > 120 and < 140).ToList();
        Assert.Equal(world.PerpKey, fills[0].MarketKey);
        int closed = Paths.HourOf(fills[1].EventTime);
        Assert.True(closed > 126, $"closed at {closed}");
        string tail = File.ReadAllLines(path).Single(l => l.Contains(",unmatched_max,", StringComparison.Ordinal));
        Assert.Contains(FormattableString.Invariant($"qty={fills[0].LastQty.Value} hours={closed - 121}"), tail, StringComparison.Ordinal);
    }

    // every dispatch is save -> wipe -> load, in worlds with expired legs and missing bars; compares the written files
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(7)]
    public void Restarting_at_every_dispatch_writes_the_same_files(int seed)
    {
        World world = Paths.Random(seed);
        (string, string) Logs(int? restart)
        {
            string dir = Directory.CreateTempSubdirectory("carry-restart-").FullName;
            world.Run(c => c with { RiskLogPath = Path.Combine(dir, "risk.csv"), EventLogPath = Path.Combine(dir, "events.csv") }, restart);
            return (File.ReadAllText(Path.Combine(dir, "risk.csv")), File.ReadAllText(Path.Combine(dir, "events.csv")));
        }

        Assert.Equal(Logs(null), Logs(1));
    }

    [Fact]
    public void Defaults_are_the_specified_ones()
    {
        SegregatedCarryConfig c = new World().Config("defaults");
        Assert.Equal((0.60m, 1.5m, 0.10m, 1.25m, 0.0012m, 0.0007m), (c.Alpha, c.Kappa, c.Deadband, c.LarRestore, c.SpotTakerFee, c.PerpTakerFee));
        Assert.Equal((0.01m, 0.10m, 3, 365, 60, 24, 24), (c.OpenBand, c.ReduceBand, c.ExcursionDays, c.RiskWindowDays,
            new SegregatedCarryConfig { Assets = c.Assets, Channel = "d" }.MinHistoryDays, c.CooldownHours, c.TransferDelayHours));
        Assert.Equal((0.01m, 0.05m, 0.05m, 0.90m, 20m), (c.BasisLimit, c.DrawdownLimit, c.TransferThreshold, c.UnifiedCap, c.Leverage));
    }

    // while the perp order of the pair is still working (its market is silent), nothing else is sent for that asset
    [Fact]
    public void No_repair_is_sent_while_an_order_of_the_pair_is_still_working()
    {
        var world = new World { MissingPerp = k => k == 121 };
        Outcome o = world.Run();
        o.AssertClean();
        Assert.Equal(121, o.Parsed("cancel_missing_bar")[0].Hour);
        Assert.Equal(122, o.Parsed("repair")[0].Hour);
    }

    [Fact]
    public void Event_rows_carry_the_positions_of_both_legs()
    {
        Outcome o = new World { SpotOpen = k => k == 121 ? 104m : null }.Run();
        Ev repair = o.Parsed("repair")[0];
        Assert.Equal("0", repair.SpotQty);
        Assert.True(Paths.Dec(repair.PerpQty) > 0m, repair.PerpQty);
    }

    // perp lot ten times coarser than spot: both legs are sized on the coarser one
    [Fact]
    public void Both_legs_are_sized_on_the_coarser_lot()
    {
        var world = new World { Hours = 8 * 24 };
        SegregatedCarryConfig config = world.Config("lots");
        using var engine = new BacktestEngine();
        foreach (BacktestVenueConfig venue in world.Venues(config))
        {
            engine.AddVenue(venue.ToVenueConfig([new SegregatedCarryPlugin()]));
        }

        foreach (Instrument i in world.Instruments())
        {
            engine.AddInstrument(i is CryptoPerpetual p ? new CryptoPerpetual(new InstrumentSpec
            {
                Id = p.Id, AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap, QuoteCurrency = Currencies.USDT,
                BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.USDT, PricePrecision = 2, SizePrecision = 0,
                PriceIncrement = new Price(0.01m, 2), SizeIncrement = new Quantity(10m, 0), MinQuantity = new Quantity(10m, 0),
                MarginInit = 0.01m, MarginMaint = 0.004m, MakerFee = 0.0005m, TakerFee = 0.0005m,
            }) : i);
        }

        var strategy = new SegregatedCarryStrategy(config);
        engine.AddStrategy(strategy);
        engine.AddData(world.Data());
        engine.Run();
        var fills = engine.GetResult().Fills;
        Assert.NotEmpty(fills);
        Assert.All(fills, f => Assert.Equal(0m, f.LastQty.Value % 10m));
    }

    // the perp short is liquidated while the spot market is silent: the orphan coins are sold only once it prints again
    [Fact]
    public void No_repair_is_sent_on_a_stale_spot_leg()
    {
        var world = new World { PerpHigh = k => k == 200 ? 400m : null, MissingSpot = k => k is >= 200 and <= 202 };
        Outcome o = world.Run(Wicks.Naked);
        Assert.NotEmpty(o.Result.Liquidations);
        Assert.Equal(203, o.Parsed("repair")[0].Hour);
    }

    // the spot leg expires, the buy-back is sent, then the perp market goes silent: retried only when it prints again
    [Fact]
    public void No_repair_is_sent_on_a_stale_perp_leg_and_nothing_else_while_repairing()
    {
        var world = new World { SpotOpen = k => k == 121 ? 104m : null, MissingPerp = k => k is >= 122 and <= 127 };
        Outcome o = world.Run();
        o.AssertClean();
        Assert.Equal([121, 128], o.Parsed("repair").Select(e => e.Hour));
        // 128 is a decision hour: the unmatched asset must not be re-entered in the same instant
        Assert.DoesNotContain(o.Parsed("enter"), e => e.Hour == 128);
    }

    [Fact]
    public void A_trim_is_rounded_up_to_the_lot()
    {
        var world = new World { Spot = Paths.Ramp(200, 400, 2m), Basis = _ => 0m };
        List<Ev> trims = world.Run().Parsed("lar_trim");
        Assert.True(trims.Count > 3);
        Assert.All(trims, t => Assert.Equal(RiskEngine.Lattice(Paths.Dec(t.SpotQty) * t.Value("fraction"), 0.001m, up: true), t.Value("qty")));
    }

    [Fact]
    public void A_comma_in_an_engine_reason_does_not_add_a_column()
    {
        var world = new World { Hours = 8 };
        SegregatedCarryConfig config = world.Config("comma");
        using BacktestEngine engine = world.Engine(config);
        var strategy = new SegregatedCarryStrategy(config);
        engine.AddStrategy(strategy);
        engine.AddData(world.Data());
        engine.Run();
        typeof(SegregatedCarryStrategy)
            .GetMethod("Note", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                [typeof(string), typeof(int), typeof(string), typeof(string), typeof(string)])!
            .Invoke(strategy, ["denied", -1, "needs 1,5 USDT,\nfree 0", "", ""]);
        Assert.Equal(["denied", "", "needs 1;5 USDT; free 0", "", ""], strategy.Events[^1].Split(',')[1..]);
    }

    // unified account: the spot leg's maintenance counts against the pooled buffer
    [Fact]
    public void Unified_buffer_charges_maintenance_on_both_legs()
    {
        var world = new World { Unified = true, Hours = 10 * 24, Spot = _ => 100m, Basis = _ => 0m };
        SegregatedCarryConfig config = world.Config("unified-maint");
        using var engine = new BacktestEngine();
        foreach (BacktestVenueConfig venue in world.Venues(config))
        {
            engine.AddVenue(venue.ToVenueConfig([new SegregatedCarryPlugin()]));
        }

        foreach (Instrument i in world.Instruments())
        {
            engine.AddInstrument(i is CurrencyPair p ? new CurrencyPair(new InstrumentSpec
            {
                Id = p.Id, AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot, QuoteCurrency = Currencies.USDT,
                BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.USDT, PricePrecision = 2, SizePrecision = 3,
                PriceIncrement = new Price(0.01m, 2), SizeIncrement = new Quantity(0.001m, 3), MinQuantity = new Quantity(0.001m, 3),
                MarginInit = 1m, MarginMaint = 0.05m, MakerFee = 0.0012m, TakerFee = 0.0012m,
            }) : i);
        }

        var strategy = new SegregatedCarryStrategy(config);
        engine.AddStrategy(strategy);
        engine.AddData(world.Data());
        engine.Run();
        List<string[]> held = strategy.RiskRows.Select(r => r.Split(',')).Where(c => c[8].Length > 0).ToList();
        Assert.NotEmpty(held);
        Assert.All(held, c =>
        {
            decimal equity = Paths.Dec(c[1]), qty = Paths.Dec(c[16]);
            Assert.Equal((equity - (qty * 100m * 0.054m)) / (qty * 100m), Paths.Dec(c[8]), 12);
        });
    }

    // a trim decided at 00:00: the row's target is what is left after it
    [Fact]
    public void The_logged_target_accounts_for_a_reduction_of_the_same_instant()
    {
        var world = new World
        {
            Hours = 20 * 24, Basis = _ => 0m, Spot = k => k < 216 ? 100m : 150m, PerpHigh = k => k < 216 ? 120m : null,
        };
        Outcome o = world.Run(c => c with { BasisRisk = false });
        Assert.Contains(o.Parsed("lar_trim"), e => e.Hour == 216);
        List<Rk> rows = o.Risk();
        Rk at = rows.First(r => r.Hour == 216), next = rows.First(r => r.Hour == 240);
        Assert.True(at[17] < at.SpotQty);
        Assert.Equal(next.SpotQty, at[17]);
    }

    // the venues start at 80/20 while the strategy wants 60/40: at the first entry (00:00) the same cash cannot be both
    // committed to the spot buy and sent to the perp wallet
    [Fact]
    public void A_transfer_never_takes_the_cash_reserved_by_a_buy_of_the_same_instant()
    {
        var world = new World { Hours = 9 * 24, Spot = _ => 100m, Basis = _ => 0m };
        SegregatedCarryConfig config = world.Config("reserve");
        using var engine = new BacktestEngine();
        foreach (BacktestVenueConfig venue in world.Venues(config with { Alpha = 0.8m }))
        {
            engine.AddVenue(venue.ToVenueConfig([new SegregatedCarryPlugin()]));
        }

        foreach (Instrument instrument in world.Instruments())
        {
            engine.AddInstrument(instrument);
        }

        var strategy = new SegregatedCarryStrategy(config);
        engine.AddStrategy(strategy);
        engine.AddData(world.Data());
        engine.Run();
        string[] enter = strategy.Events.Select(e => e.Split(',')).First(c => c[1] == "enter");
        string[] request = strategy.Events.Select(e => e.Split(',')).First(c => c[1] == "transfer_request");
        Assert.Equal(enter[0], request[0]);
        decimal bought = Paths.Dec(enter[3].Split(' ')[0]["qty=".Length..]);
        decimal amount = Paths.Dec(request[3].Split(' ')[0]["amount=".Length..]);
        Assert.InRange(amount, 1m, 80_000m - (bought * 101m * 1.0012m));
        Assert.DoesNotContain(engine.GetResult().Orders, o => o.Status is OrderStatus.Denied or OrderStatus.Rejected);
    }
}
