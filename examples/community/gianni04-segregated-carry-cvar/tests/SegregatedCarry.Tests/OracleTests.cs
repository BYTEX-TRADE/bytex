namespace SegregatedCarry.Tests;

/// <summary>Every column of the daily risk log, recomputed from the market data, the fills and the transfer events alone.</summary>
public sealed class OracleTests
{
    private const int Lookback = 3, Delay = 48;

    private static World Noisy(int seed, int days)
    {
        int hours = days * 24;
        decimal[] spot = Paths.Walk(seed, hours, 80);
        var r = new Random(seed * 31);
        decimal[] basis = Enumerable.Range(0, hours + 2).Select(_ => r.Next(-40, 61) / 100m).ToArray();
        decimal[] wick = Enumerable.Range(0, hours + 2).Select(_ => r.Next(0, 40) == 0 ? r.Next(1, 12) / 100m : 0m).ToArray();
        decimal[] funding = Enumerable.Range(0, hours + 2).Select(_ => r.Next(2, 30) / 10_000m).ToArray();
        return new World { Hours = hours, Spot = k => spot[k], Basis = k => basis[k], Funding = k => funding[k], PerpHigh = k => wick[k] == 0m ? null : spot[k] * (1m + wick[k]) };
    }

    private static decimal Es(IReadOnlyList<decimal> x, decimal a)
    {
        int n = x.Count, k = (int)decimal.Ceiling(n * a);
        return (((k - (n * a)) * x[k - 1]) + x.Skip(k).Sum()) / (n * (1m - a));
    }

    private static void Close(decimal expected, decimal actual, string what) =>
        Assert.True(Math.Abs(expected - actual) <= 0.000001m, $"{what}: expected {expected}, logged {actual}");

    [Theory]
    [InlineData(3, 10, 45)]
    [InlineData(8, 10, 45)]
    [InlineData(21, 10, 45)]
    [InlineData(3, 60, 75)] // more than 100 samples: VaR99 and CVaR99 differ
    [InlineData(8, 60, 75)]
    public void Risk_log_matches_an_independent_recomputation(int seed, int window, int days)
    {
        World world = Noisy(seed, days);
        Outcome o = world.Run(c => c with { LookbackDays = Lookback, RiskWindowDays = window, TransferDelayHours = Delay, TransferThreshold = 0.001m, Gz = true });
        o.AssertClean();
        var data = world.Data();
        Dictionary<int, Bar> Bars(MarketKey key) => data.OfType<Bar>().Where(b => b.CandleSeries.MarketKey == key).ToDictionary(b => Paths.HourOf(b.EventTime));
        Dictionary<int, Bar> spot = Bars(world.SpotKey), perp = Bars(world.PerpKey);
        var rates = data.OfType<FundingRateUpdate>().Where(f => f.MarketKey == world.SpotKey).ToDictionary(f => Paths.HourOf(f.EventTime), f => f.Rate);
        decimal Rates(int from, int to) => rates.Where(p => p.Key > from && p.Key <= to).Sum(p => p.Value);
        decimal Held(MarketKey key, int hour) => o.Result.Fills.Where(f => f.MarketKey == key && Paths.HourOf(f.EventTime) <= hour)
            .Sum(f => f.Side == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value);
        var requests = o.Parsed("transfer_request");
        var curve = o.Result.EquityCurves[Currencies.USDT].Where(p => p.Timestamp.Value % 3_600_000_000_000L == 0)
            .Select(p => (Hour: Paths.HourOf(p.Timestamp), p.Equity)).ToList();
        int checkedVar = 0, inFlight = 0;
        foreach (string[] c in o.Rows.Select(x => x.Split(',')))
        {
            int now = Paths.HourOf(c[0]);
            decimal N(int i) => Paths.Dec(c[i]);
            // the peak ignores instants at which a held leg has a missing or zero-volume bar
            bool Traded(MarketKey key, Dictionary<int, Bar> bars, int h) => Held(key, h) == 0m || (bars.TryGetValue(h, out Bar b) && b.Volume.Value > 0m);
            decimal equity = N(1), peak = curve.Where(p => p.Hour <= now && Traded(world.SpotKey, spot, p.Hour) && Traded(world.PerpKey, perp, p.Hour)).Max(p => p.Equity);
            Close(peak, N(5), $"peak {now}");
            Close(RiskEngine.GrossmanZhou(equity, peak, 0.05m), N(6), $"gz {now}");
            decimal bridge = requests.Where(q => q.Hour < now && now < q.Hour + Delay).Sum(q => q.Value("amount"));
            inFlight += bridge > 0m ? 1 : 0;
            Close(bridge, N(4), $"bridge {now}");
            decimal cash = 60_000m - o.Result.Fills.Where(f => f.MarketKey == world.SpotKey && Paths.HourOf(f.EventTime) <= now)
                .Sum(f => (f.Side == OrderSide.Buy ? 1m : -1m) * f.LastQty.Value * f.LastPx.Value + f.Commission.Amount);
            cash += requests.Sum(q =>
            {
                bool fromSpot = q.Detail.Contains("from=BINANCESPOT", StringComparison.Ordinal);
                return fromSpot ? (q.Hour < now ? -q.Value("amount") : 0m) : (q.Hour + Delay <= now ? q.Value("amount") : 0m);
            });
            Close(cash + (Held(world.SpotKey, now) * spot[now].Close.Value), N(2), $"spot wallet {now}");
            Close(equity - N(2) - N(4), N(3), $"perp wallet {now}");
            Close(0.6m * equity, N(13), $"cap_alpha {now}");
            decimal shortNotional = -Held(world.PerpKey, now) * perp[now].Close.Value;
            if (shortNotional > 0m)
            {
                // money requested out of the perp wallet at this instant is already gone for the buffer
                decimal leaving = requests.Where(q => q.Hour == now && q.Detail.Contains("from=BINANCEPERP", StringComparison.Ordinal)).Sum(q => q.Value("amount"));
                Close((N(3) - leaving - (0.004m * shortNotional)) / shortNotional, N(8), $"buffer {now}");
            }
            Close(Held(world.SpotKey, now), N(15), $"spot qty {now}");
            Close(-Held(world.PerpKey, now), N(16), $"perp qty {now}");
            Close(Held(world.SpotKey, now + 1), N(17), $"target qty {now}"); // decisions of this instant fill in the next bar
            Close(spot[now].Close.Value, N(18), $"spot px {now}");
            Close(perp[now].Close.Value, N(19), $"perp px {now}");
            Close(Rates(now - (Lookback * 24), now) / Lookback, N(20), $"phi {now}");
            Close((N(19) - N(18)) / N(18), N(21), $"basis {now}");
            Close(Rates(now - 24, now), N(22), $"funding_24h {now}");

            // 8h samples no older than the window
            var stamps = Enumerable.Range(1, now / 8).Select(k => k * 8).Where(t => t > now - (window * 24)).ToList();
            var excursions = stamps.Where(t => t + 72 <= now)
                .Select(t => (Enumerable.Range(t + 1, 72).Max(h => perp[h].High.Value) / perp[t].Close.Value) - 1m).Order().ToList();
            if (c[9].Length > 0)
            {
                Close(Math.Max(0m, Es(excursions, 0.99m)), N(9), $"cvar_up {now}");
            }

            decimal notional = N(17) * N(18);
            Close(notional, N(7), $"notional {now}");
            var losses = stamps.Where(t => t - 24 >= 8).Select(t => -notional * (((spot[t].Close.Value - spot[t - 24].Close.Value
                - (perp[t].Close.Value - perp[t - 24].Close.Value)) / spot[t - 24].Close.Value) + Rates(t - 24, t))).Order().ToList();
            if (notional > 0m && losses.Count > 0)
            {
                checkedVar++;
                Close(losses[(int)decimal.Ceiling(losses.Count * 0.95m) - 1], N(10), $"var95 {now}");
                Close(losses[(int)decimal.Ceiling(losses.Count * 0.99m) - 1], N(11), $"var99 {now}");
                Close(Es(losses, 0.99m), N(12), $"cvar99 {now}");
                decimal unit = Es(losses, 0.99m) / notional;
                if (unit > 0m)
                {
                    Close(0.01m * equity / unit, N(14), $"cap_bar {now}");
                }
            }
        }

        Assert.True(checkedVar > 10, $"only {checkedVar} VaR rows");
        Assert.True(inFlight > 0, "no row with a transfer in flight");
    }
}
