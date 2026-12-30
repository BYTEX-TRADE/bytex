using System.Collections.Concurrent;

namespace SegregatedCarry.Tests;

/// <summary>Delta neutrality at every hourly dispatch and the equity identity, over seeded random worlds.</summary>
public sealed class InvariantTests
{
    private const decimal Start = 100_000m;
    private static readonly ConcurrentDictionary<int, (World World, Outcome Outcome, List<IData> Data)> Runs = new();

    private static (World World, Outcome Outcome, List<IData> Data) Run(int seed) => Runs.GetOrAdd(seed, s =>
    {
        World world = Paths.Random(s);
        return (world, world.Run(), world.Data());
    });

    public static TheoryData<int> Seeds() => new(Enumerable.Range(1, 36));

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Legs_are_equal_at_every_dispatch_unless_a_repair_is_due(int seed)
    {
        var (world, o, data) = Run(seed);
        o.AssertClean();
        var bars = data.OfType<Bar>().Select(b => (b.CandleSeries.MarketKey, Paths.HourOf(b.EventTime))).ToHashSet();
        // a repair, or (the cancel needs its 1 s latency) a missing-bar cancel whose repair follows at the next dispatch
        var repairs = o.Parsed("repair", "cancel_missing_bar").Select(e => e.Hour).ToHashSet();
        var fills = o.Result.Fills.OrderBy(f => f.EventTime.Value).ToList();
        decimal spot = 0m, perp = 0m;
        int next = 0;
        for (int k = 1; k <= world.Hours; k++)
        {
            while (next < fills.Count && fills[next].EventTime.Value <= World.At(k).Value + 1_000_000_000L)
            {
                var f = fills[next++];
                decimal q = f.Side == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value;
                if (f.MarketKey == world.SpotKey)
                {
                    spot += q;
                }
                else
                {
                    perp += q;
                }
            }

            if (spot == -perp)
            {
                continue;
            }

            MarketKey needed = spot > -perp ? world.SpotKey : world.PerpKey;
            Assert.True(repairs.Contains(k) || !bars.Contains((needed, k)), $"seed {seed}, bar {k}: spot {spot} perp {perp}, no repair");
        }

        Assert.Equal((0m, 0m), (spot, perp));
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Equity_is_start_plus_trading_and_funding(int seed)
    {
        var (world, o, data) = Run(seed);
        var close = data.OfType<Bar>().ToDictionary(b => (b.CandleSeries.MarketKey, Paths.HourOf(b.EventTime)), b => b.Close.Value);
        Assert.NotEmpty(o.Result.Fills);
        foreach (Rk row in o.Risk())
        {
            long at = World.At(row.Hour).Value + 1_000_000_000L;
            decimal equity = Start + o.Result.Funding.Where(f => f.Timestamp.Value <= at).Sum(f => f.Amount);
            foreach (MarketKey key in new[] { world.SpotKey, world.PerpKey })
            {
                decimal qty = 0m;
                foreach (var f in o.Result.Fills.Where(f => f.MarketKey == key && f.EventTime.Value <= at))
                {
                    decimal q = f.Side == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value;
                    qty += q;
                    equity -= (q * f.LastPx.Value) + f.Commission.Amount;
                }

                if (qty != 0m)
                {
                    int k = row.Hour;
                    while (!close.ContainsKey((key, k)))
                    {
                        k--;
                    }

                    equity += qty * close[(key, k)];
                }
            }

            Assert.True(Math.Abs(equity - row.Equity) <= 0.00000001m, $"seed {seed} hour {row.Hour}: {row.Equity} vs {equity}");
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void No_order_is_denied_or_rejected_and_nothing_goes_negative(int seed)
    {
        var (_, o, _) = Run(seed);
        Assert.Empty(o.Parsed("denied", "rejected"));
        Assert.DoesNotContain(o.Result.Orders, x => x.Status is OrderStatus.Denied or OrderStatus.Rejected);
        Assert.All(o.Result.Accounts, a => Assert.True(a.Total >= 0m, $"{a}"));
    }

    [Fact]
    public void The_random_worlds_exercise_the_strategy()
    {
        var all = Enumerable.Range(1, 36).SelectMany(s => Run(s).Outcome.Parsed()).GroupBy(e => e.Type).ToDictionary(g => g.Key, g => g.Count());
        foreach (string type in new[] { "enter", "exit", "upsize", "cap_reduce", "expired", "repair", "cancel_missing_bar", "transfer_request", "transfer_landed", "flatten" })
        {
            Assert.True(all.GetValueOrDefault(type) > 0, $"no {type}: {string.Join(' ', all.Select(p => p.Key + "=" + p.Value))}");
        }
    }
}
