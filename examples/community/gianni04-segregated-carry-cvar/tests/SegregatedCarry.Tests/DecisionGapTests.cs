using System.Globalization;

namespace SegregatedCarry.Tests;

/// <summary>Decision-rule behaviour that mutation testing showed unpinned: caps, deadbands, sizing limits, joint losses.</summary>
public sealed class DecisionGapTests
{
    private static decimal D(string s) => Paths.Dec(s);

    private sealed record Ran(SegregatedCarryStrategy Strategy, List<Ev> Events, List<Rk> Rows, IReadOnlyList<Order> Orders, BacktestResult Result);

    private static Ran Run(World world, string channel, Func<SegregatedCarryConfig, SegregatedCarryConfig>? change = null,
        decimal? venueAlpha = null, Func<Instrument, Instrument>? instrument = null, Func<IData, IData>? data = null)
    {
        SegregatedCarryConfig config = world.Config(channel);
        config = change?.Invoke(config) ?? config;
        using var engine = new BacktestEngine();
        foreach (BacktestVenueConfig venue in world.Venues(venueAlpha is { } a ? config with { Alpha = a } : config))
        {
            engine.AddVenue(venue.ToVenueConfig([new SegregatedCarryPlugin()]));
        }

        foreach (Instrument i in world.Instruments())
        {
            engine.AddInstrument(instrument?.Invoke(i) ?? i);
        }

        var strategy = new SegregatedCarryStrategy(config);
        engine.AddStrategy(strategy);
        engine.AddData(world.Data().Select(d => data?.Invoke(d) ?? d).ToList());
        engine.Run();
        var events = strategy.Events.Select(e => e.Split(',')).Select(c => new Ev(Paths.HourOf(c[0]), c[1], c[2], c[3], c[4], c[5])).ToList();
        var rows = strategy.RiskRows.Select(r => r.Split(',')).Select(c => new Rk(Paths.HourOf(c[0]), c)).ToList();
        return new Ran(strategy, events, rows, engine.Cache.Orders(), engine.GetResult());
    }

    private static InstrumentSpec Spec(Instrument i, decimal minQuantity = 0.001m, decimal minNotional = 5m, decimal? marginMaint = null) => new()
    {
        Id = i.Id, AssetClass = AssetClass.Crypto, InstrumentClass = i is CurrencyPair ? InstrumentClass.Spot : InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT, BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.USDT, PricePrecision = 2, SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2), SizeIncrement = new Quantity(0.001m, 3), MinQuantity = new Quantity(minQuantity, 3),
        MinNotional = new Money(minNotional, Currencies.USDT), MarginInit = i.MarginInit, MarginMaint = marginMaint ?? i.MarginMaint,
        MakerFee = i.MakerFee, TakerFee = i.TakerFee,
    };

    private static Instrument Remake(Instrument i, InstrumentSpec spec) => i is CurrencyPair ? new CurrencyPair(spec) : new CryptoPerpetual(spec);

    private static decimal Qty(Ev e) => e.Value("qty");

    [Fact]
    public void Nothing_is_transferred_once_flattening_has_started()
    {
        var world = new World { Hours = 20 * 24, Spot = Paths.Ramp(200, 40, 0.5m), Basis = _ => 0m };
        Ran o = Run(world, "flat-transfer", c => c with { FlattenAt = World.Iso(210), Lar = false });
        Assert.DoesNotContain(o.Events, e => e.Type == "transfer_request" && e.Hour >= 210);
    }

    // a restored transfer due between two bars must land at its due instant, not at the next bar
    [Fact]
    public void A_restored_transfer_lands_at_its_due_instant()
    {
        var world = new World { Hours = 48 };
        SegregatedCarryConfig config = world.Config("half-hour");
        var saved = new CarryState { Assets = [new AssetState()] };
        long due = World.At(30).Value + 1_800_000_000_000L;
        saved.Legs.Add(new CashLeg { Venue = "BINANCESPOT", Amount = 10m, Due = due });
        var strategy = new SegregatedCarryStrategy(config with { TradingStart = World.Iso(47) });
        strategy.LoadState(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(saved));
        using BacktestEngine engine = world.Engine(config);
        engine.AddStrategy(strategy);
        engine.AddData(world.Data());
        engine.Run();
        Assert.Equal(due, Assert.Single(engine.GetResult().ModuleCharges).Timestamp.Value);
    }

    [Fact]
    public void Nothing_is_entered_before_one_hedged_return_exists()
    {
        var world = new World { Hours = 6 * 24 };
        Ran o = Run(world, "no-history", c => c with { MinHistoryDays = 0, Lar = false, BasisRisk = false });
        Assert.Equal(32, o.Events.First(e => e.Type == "enter").Hour); // first 24h return is sampled at bar 32
    }

    [Fact]
    public void The_unified_account_is_capped_at_90_percent()
    {
        var world = new World { Unified = true, Hours = 12 * 24, Spot = _ => 100m, Basis = _ => 0m };
        Ran o = Run(world, "unified-cap", c => c with { BasisRisk = false });
        Ev enter = o.Events.First(e => e.Type == "enter");
        Assert.InRange(Qty(enter) * 100m / enter.Value("equity"), 0.89m, 0.9m);
    }

    // BTC fills the whole cap; ETH's signal appears later and finds no room, although the pooled account has free cash
    [Fact]
    public void A_later_asset_gets_only_the_room_left()
    {
        var world = new World
        {
            Unified = true, Hours = 16 * 24, Spot = _ => 100m, Basis = _ => 0m,
            More = [new Coin("ETH") { Funding = k => k < 200 ? -0.001m : 0.01m }],
        };
        Ran o = Run(world, "room", c => c with { BasisRisk = false, Deadband = 0.05m, Weights = "equal", Gz = false });
        Assert.Contains(o.Events, e => e.Type == "enter" && e.Asset == "BTC");
        Assert.DoesNotContain(o.Events, e => e.Type == "enter" && e.Asset == "ETH");
    }

    // a deadband wider than the position must not keep a locked (gz = 0) book open
    [Fact]
    public void A_zero_grossman_zhou_multiplier_closes_everything_whatever_the_deadband()
    {
        var world = new World { Hours = 30 * 24, Spot = _ => 100m, Basis = k => k < 250 ? 0m : 20m };
        Ran o = Run(world, "gz-zero", c => c with { Lar = false, BasisRisk = false, Deadband = 0.70m, EntryMultiple = 0m });
        // entries need target > deadband, so enter with a normal one first
        Assert.DoesNotContain(o.Events, e => e.Type == "enter");
        Ran normal = Run(world, "gz-zero-2", c => c with { Lar = false, BasisRisk = false, Deadband = 0.55m });
        Assert.Contains(normal.Events, e => e.Type == "enter");
        Assert.Contains(normal.Events, e => e.Type == "cap_reduce" && e.Value("gz") == 0m);
        Assert.Equal(0m, normal.Rows[^1].SpotQty);
    }

    // the coins rally 50 %: notional is far above alpha * E, and a tiny basis loss makes gz < 1; its own cut is inside the deadband
    [Fact]
    public void A_small_grossman_zhou_cut_never_trims_a_drifted_book()
    {
        var world = new World { Hours = 30 * 24, Spot = Paths.Ramp(200, 100, 0.5m), Basis = k => k < 400 ? 0m : 0.8m };
        Ran o = Run(world, "gz-drift", c => c with { Lar = false, BasisRisk = false });
        Assert.InRange(o.Rows.First(r => r.Hour > 400)[6], 0.8m, 0.999m);
        Assert.DoesNotContain(o.Events, e => e.Type == "cap_reduce");
    }

    // GZ's cut clears the deadband but the book, having fallen 20 %, is within the deadband of the reduced cap
    [Fact]
    public void A_reduction_smaller_than_the_deadband_is_not_traded()
    {
        var world = new World { Hours = 30 * 24, Spot = k => k < 250 ? 100m : 80m, Basis = k => k < 250 ? 0m : 2.5m };
        Ran o = Run(world, "inside-deadband", c => c with { Lar = false, BasisRisk = false });
        Assert.InRange(o.Rows.First(r => r.Hour > 250)[6], 0.55m, 0.8m);
        Assert.DoesNotContain(o.Events, e => e.Type == "cap_reduce");
    }

    // two held assets: the cut is shared in proportion to notional, valued at spot, rounded up to the lot
    [Fact]
    public void A_cap_reduction_is_pro_rata_on_spot_notional_and_rounded_up()
    {
        var world = new World
        {
            Hours = 30 * 24, Spot = _ => 100m, Basis = k => k < 250 ? 0m : 6m,
            More = [new Coin("ETH", 3m) { Funding = _ => 0.002m }],
        };
        Ran o = Run(world, "pro-rata", c => c with { Lar = false, BasisRisk = false });
        List<Ev> cuts = o.Events.Where(e => e.Type == "cap_reduce").ToList();
        cuts = cuts.Where(e => e.Hour == cuts[0].Hour).ToList();
        Assert.Equal(2, cuts.Count);
        decimal Price(Ev e) => o.Result.Orders.Count > 0 && e.Asset == "ETH" ? 300m : 100m;
        decimal kept = cuts.Sum(e => D(e.SpotQty) * Price(e));
        Assert.Equal(kept, cuts[0].Value("notional"));
        decimal equity = o.Result.EquityCurves[Currencies.USDT].First(p => p.Timestamp.Value == World.At(cuts[0].Hour).Value).Equity;
        decimal cap = cuts[0].Value("gz") * 0.6m * equity;
        Assert.All(cuts, e =>
        {
            decimal current = D(e.SpotQty) * Price(e);
            Assert.Equal(RiskEngine.Lattice((current - (current * cap / kept)) / Price(e), 0.001m, up: true), Qty(e));
        });
    }

    // venues start 80/20 with the transfer still in flight and no bridge: the money leaving is not spendable
    [Fact]
    public void A_buy_never_spends_cash_that_is_leaving_the_spot_wallet()
    {
        var world = new World { Hours = 9 * 24, Spot = _ => 100m, Basis = _ => 0m, Funding = k => k < 126 ? -0.001m : 0.003m };
        Ran o = Run(world, "pending-spot", c => c with { BridgeVenue = "", BasisRisk = false, LookbackDays = 1 }, venueAlpha: 0.8m);
        Ev request = o.Events.First(e => e.Type == "transfer_request"), enter = o.Events.First(e => e.Type == "enter");
        Assert.InRange(enter.Hour, request.Hour + 1, request.Hour + 23);
        Assert.True(Qty(enter) * 101m * 1.0012m <= 80_000m - request.Value("amount"), $"{Qty(enter)}");
    }

    // the mirror case on the margin side, made binding by leverage 1
    [Fact]
    public void An_entry_never_margins_cash_that_is_leaving_the_perp_wallet()
    {
        var world = new World { Hours = 9 * 24, Spot = _ => 100m, Basis = _ => 0m, Funding = k => k < 126 ? -0.001m : 0.003m };
        Ran o = Run(world, "pending-perp", c => c with { BridgeVenue = "", BasisRisk = false, Leverage = 1m, LookbackDays = 1, Alpha = 0.9m, Deadband = 0.02m }, venueAlpha: 0.6m);
        Ev request = o.Events.First(e => e.Type == "transfer_request"), enter = o.Events.First(e => e.Type == "enter");
        Assert.InRange(enter.Hour, request.Hour + 1, request.Hour + 23);
        Assert.True(Qty(enter) * 101m <= 40_000m - request.Value("amount"), $"{Qty(enter)}");
    }

    // the first entry and the first transfer out of the perp wallet coincide: the LaR cap uses the book about to exist
    [Fact]
    public void A_transfer_leaves_the_margin_the_entry_of_the_same_instant_needs()
    {
        var world = new World { Hours = 9 * 24, Spot = _ => 100m, Basis = _ => 0m, PerpHigh = _ => 160m };
        Ran o = Run(world, "book-of-target", c => c with { BasisRisk = false }, venueAlpha: 0.45m);
        Ev request = o.Events.First(e => e.Type == "transfer_request"), enter = o.Events.First(e => e.Type == "enter");
        Assert.Equal(enter.Hour, request.Hour);
        decimal notional = Qty(enter) * 100m;
        Assert.True(request.Value("amount") <= 55_000m - (notional * (1.25m * 1.5m * 0.6m)) - (notional * 0.004m) + 0.01m, $"{request.Value("amount")}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Nothing_is_sent_below_the_venue_minimums(bool quantity)
    {
        var world = new World { Hours = 9 * 24 };
        Ran o = Run(world, "minimum-" + quantity.ToString(CultureInfo.InvariantCulture), instrument: i => Remake(i,
            quantity ? Spec(i, minQuantity: 100_000m) : Spec(i, minNotional: 10_000_000m)));
        Assert.Empty(o.Orders);
        Assert.DoesNotContain(o.Events, e => e.Type is "enter" or "denied");
    }

    [Fact]
    public void Every_closing_order_is_reduce_only()
    {
        var world = new World { Hours = 25 * 24, Spot = Paths.Ramp(200, 200, 1.5m), SpotOpen = k => k == 121 ? 104m : null };
        Ran o = Run(world, "reduce-only");
        Assert.Contains(o.Events, e => e.Type == "repair");
        var closing = o.Orders.Where(x => x.Side == (x.MarketKey == world.SpotKey ? OrderSide.Sell : OrderSide.Buy)).ToList();
        Assert.NotEmpty(closing);
        Assert.All(closing, x => Assert.True(x.IsReduceOnly));
    }

    // unified, spot haircut 5 %: the entry is sized so that the restore level holds with both maintenances
    [Fact]
    public void Unified_entry_sizing_reserves_spot_maintenance()
    {
        var world = new World { Unified = true, Hours = 12 * 24, Spot = _ => 100m, Basis = _ => 0m, PerpHigh = _ => 160m };
        Ran o = Run(world, "unified-size", c => c with { BasisRisk = false },
            instrument: i => i is CurrencyPair ? Remake(i, Spec(i, marginMaint: 0.05m)) : i);
        Rk held = o.Rows.First(r => r.Notional > 0m && r.SpotQty > 0m);
        Assert.InRange(held.Buffer, 1.25m * 1.5m * 0.6m * 0.999m, 1.25m * 1.5m * 0.6m * 1.01m);
    }

    // two assets with their own fat-tailed basis noise and gaps in one: weights use each CVaR99, book figures use joint days only
    [Theory]
    [InlineData(9)]
    [InlineData(17)]
    public void Two_asset_tail_figures_use_joint_days_and_the_weights_use_cvar99(int seed)
    {
        var r = new Random(seed);
        decimal[][] noise = Enumerable.Range(0, 2).Select(_ => Enumerable.Range(0, (40 * 24) + 2)
            .Select(_ => r.Next(0, 25) == 0 ? r.Next(-60, 61) / 100m : r.Next(-15, 16) / 100m).ToArray()).ToArray();
        var world = new World { Hours = 40 * 24, More = [new Coin("ETH", 3m) { MissingSpot = k => k is 160 or 328 }] };
        IData Noisy(IData d)
        {
            if (d is not Bar b || !b.CandleSeries.MarketKey.Value.Contains("PERP", StringComparison.Ordinal))
            {
                return d;
            }

            bool eth = b.CandleSeries.MarketKey == world.PerpOf("ETH");
            decimal add = noise[eth ? 1 : 0][Paths.HourOf(b.EventTime)] * (eth ? 3m : 1m);
            return new Bar(b.CandleSeries, b.Open, new Price(b.High.Value + 6m, 2), new Price(b.Low.Value - 6m, 2),
                new Price(b.Close.Value + add, 2), b.Volume, b.EventTime, b.EventTime);
        }

        Ran o = Run(world, "joint-" + seed.ToString(CultureInfo.InvariantCulture), c => c with { MinHistoryDays = 20, Lar = false, Gz = false, Deadband = 0.02m }, data: Noisy);
        var bars = world.Data().Select(Noisy).OfType<Bar>().ToDictionary(b => (b.CandleSeries.MarketKey, Paths.HourOf(b.EventTime)), b => b.Close.Value);
        Dictionary<int, decimal> Returns(string coin, int now) => Enumerable.Range(4, (now / 8) - 3).Select(k => k * 8)
            .Where(t => bars.ContainsKey((world.SpotOf(coin), t)) && bars.ContainsKey((world.SpotOf(coin), t - 24)))
            .ToDictionary(t => t, t => ((bars[(world.SpotOf(coin), t)] - bars[(world.SpotOf(coin), t - 24)]
                - (bars[(world.PerpOf(coin), t)] - bars[(world.PerpOf(coin), t - 24)])) / bars[(world.SpotOf(coin), t - 24)]) + 0.003m);
        static decimal Es(decimal[] x, decimal a)
        {
            int k = (int)decimal.Ceiling(x.Length * a);
            return (((k - (x.Length * a)) * x[k - 1]) + x.Skip(k).Sum()) / (x.Length * (1m - a));
        }

        List<Ev> enters = o.Events.Where(e => e.Type == "enter").ToList();
        Assert.Equal(["BTC", "ETH"], enters.Select(e => e.Asset));
        int at = enters[0].Hour;
        Assert.Equal(at, enters[1].Hour);
        decimal Score(string coin) => 0.003m / Math.Max(Es(Returns(coin, at).Values.Select(v => -v).Order().ToArray(), 0.99m), 0.0001m);
        decimal ratio = Qty(enters[1]) * bars[(world.SpotOf("ETH"), at)] / (Qty(enters[0]) * bars[(world.SpotOf("BTC"), at)]);
        Assert.InRange(ratio / (Score("ETH") / Score("BTC")), 0.995m, 1.005m);

        int checkedRows = 0;
        foreach (Rk row in o.Rows)
        {
            decimal btc = row[17] * row[18], eth = row[25] * row[26];
            if (btc <= 0m || eth <= 0m)
            {
                continue;
            }

            Dictionary<int, decimal> b = Returns("BTC", row.Hour), e = Returns("ETH", row.Hour);
            decimal[] losses = b.Keys.Where(e.ContainsKey).Select(t => -((btc * b[t]) + (eth * e[t]))).Order().ToArray();
            Assert.True(losses.Length < b.Count);
            Assert.Equal(losses[(int)decimal.Ceiling(losses.Length * 0.95m) - 1], row[10], 8);
            Assert.Equal(losses[(int)decimal.Ceiling(losses.Length * 0.99m) - 1], row[11], 8);
            Assert.Equal(Es(losses, 0.99m), row[12], 8);
            checkedRows++;
        }

        Assert.True(checkedRows > 5, $"{checkedRows} rows");
    }

    // the coins fall 20 %, leaving a book smaller than the (wide) deadband; gz then hits zero and must still close it
    [Fact]
    public void A_zero_multiplier_closes_a_book_smaller_than_the_deadband()
    {
        var world = new World { Hours = 30 * 24, Spot = k => k < 200 ? 100m : 80m, Basis = k => k < 250 ? 0m : 20m };
        Ran o = Run(world, "gz-zero-small", c => c with { Lar = false, BasisRisk = false, Deadband = 0.55m });
        Assert.Contains(o.Events, e => e.Type == "enter");
        Assert.Contains(o.Events, e => e.Type == "cap_reduce" && e.Value("gz") == 0m);
        Assert.Equal(0m, o.Rows[^1].SpotQty);
    }

    // more than 100 fat-tailed samples, so VaR99 and CVaR99 differ: the entry cap is 1 % of equity over CVaR99
    [Fact]
    public void Basis_at_risk_uses_the_expected_shortfall()
    {
        var r = new Random(5);
        decimal[] noise = Enumerable.Range(0, (60 * 24) + 2).Select(_ => r.Next(0, 20) == 0 ? r.Next(-300, 301) / 100m : r.Next(-20, 21) / 100m).ToArray();
        var world = new World { Hours = 60 * 24, Spot = _ => 100m, Basis = k => noise[k], Funding = _ => 0.0002m };
        Ran o = Run(world, "bar-es", c => c with { EntryMultiple = 0m, MinHistoryDays = 45, Lar = false, Gz = false });
        Ev enter = o.Events.First(e => e.Type == "enter");
        var bars = world.Data().OfType<Bar>().ToDictionary(b => (b.CandleSeries.MarketKey, Paths.HourOf(b.EventTime)), b => b.Close.Value);
        decimal[] losses = Enumerable.Range(4, (enter.Hour / 8) - 3).Select(k => k * 8)
            .Select(t => -(((-(bars[(world.PerpKey, t)] - bars[(world.PerpKey, t - 24)])) / 100m) + 0.0006m)).Order().ToArray();
        int rank = (int)decimal.Ceiling(losses.Length * 0.99m);
        decimal es = (((rank - (losses.Length * 0.99m)) * losses[rank - 1]) + losses.Skip(rank).Sum()) / (losses.Length * 0.01m);
        Assert.True(es > losses[rank - 1]);
        Assert.Equal(0.01m * enter.Value("equity") / es, enter.Value("cap"), 6);
    }
}
