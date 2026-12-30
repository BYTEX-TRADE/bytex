using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Xunit;

namespace DepthWedge.Tests;

/// <summary>Seeded random markets and signals: only the invariants of <see cref="Sim.Check"/> and restart equality.</summary>
public sealed class RandomScenarioTests
{
    private static (List<IData> Data, Func<decimal, int> Signal, DepthWedgeConfig Config) Scenario(int seed)
    {
        var random = new Random(seed);
        Dictionary<decimal, int> signals = [];
        List<IData> data = [];
        decimal bid = 10_000m;
        decimal time = 0m;
        for (int k = 0; k < 300; k++)
        {
            bid += random.Next(12) == 0 ? random.Next(-600, 601) * 0.1m : random.Next(-15, 16) * 0.1m;
            signals[time] = random.Next(4) == 0 ? (random.Next(2) == 0 ? 1 : -1) : 0;
            decimal size = random.Next(1, 100) * 0.02m;
            data.Add(random.Next(40) == 0 ? W.Book(time, bid, levels: 0) : W.Book(time, bid, size: size));
            decimal step = random.Next(30) == 0 ? random.Next(121, 2000) : 30m;
            for (int p = random.Next(3); p > 0; p--)
            {
                bool sell = random.Next(2) == 0;
                decimal price = (sell ? bid : bid + 0.2m) + random.Next(-3, 4) * 0.1m;
                data.Add(W.Print(time + random.Next(1, 30) + 0.5m * p, price, random.Next(1, 300) * 0.02m,
                    sell ? AggressorSide.Seller : AggressorSide.Buyer));
            }

            time += step;
        }

        DepthWedgeConfig config = W.Config(c => c with
        {
            QueueShield = seed % 2 == 0, EntryMode = seed % 5 == 0 ? "market" : "postOnly", CooldownMinutes = seed % 3,
            MaxHoldMinutes = 2 + seed % 7, StopBps = 20 + seed % 30, TakeBps = 20 + seed % 40, MaxEntriesPerDay = 100,
        });
        return ([.. data.OrderBy(d => d.EventTime.Value)], t => signals.GetValueOrDefault(t), config);
    }

    public static TheoryData<int> Seeds => new(Enumerable.Range(100, 40));

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Invariants_hold_on_every_book_and_a_restart_changes_nothing(int seed)
    {
        (List<IData> data, Func<decimal, int> signal, DepthWedgeConfig config) = Scenario(seed);
        using Sim whole = Sim.Run(config, signal, data, s =>
        {
            Assert.True(Math.Abs(s.NetPosition) <= 1.0m, "doubled");
            if (s.NetPosition != 0m)
            {
                Assert.True(s.Counters.EntriesFilled > 0);
            }
        });
        Assert.NotEmpty(whole.Fills);

        using Sim parts = new(config, signal);
        int previous = 0;
        foreach (int split in new[] { data.Count / 5, data.Count / 3, data.Count / 2, 3 * data.Count / 4 })
        {
            parts.Feed(data.Skip(previous).Take(split - previous));
            parts.Restart();
            previous = split;
        }

        parts.Feed(data.Skip(previous));
        Assert.Equal(whole.Fills, parts.Fills);
        Assert.Equal(whole.Describe(), parts.Describe());
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(whole.S.Counters), System.Text.Json.JsonSerializer.Serialize(parts.S.Counters));
    }

    [Fact]
    public void Restoring_a_pending_entry_without_its_order_must_not_block_trading_for_ever()
    {
        using Sim before = new(W.Config(), s => s == 0 ? 1 : 0);
        before.Feed([W.Book(0), W.Book(30)]);
        Assert.True(before.S.HasPendingEntry);

        // A new process whose order cache is empty: only the strategy state comes back.
        using Sim after = new(W.Config(), _ => 1);
        after.S.Restore(before.S.Snapshot());
        after.Engine.AddData(W.Flat(3600, 4500));
        after.Engine.Run();
        Assert.NotEmpty(after.Orders);
    }

    [Fact]
    public void Restoring_an_exit_in_flight_without_its_order_must_not_abandon_the_position()
    {
        // Saved between the hold exit decision at 60 and its arrival at 61.
        using Sim before = new(W.Config(c => c with { EntryMode = "market", MaxHoldMinutes = 1 }), s => s == 0 ? 1 : 0);
        before.Feed([W.Book(0), W.Book(30), W.Book(60)]);
        Assert.Single(before.Exits);
        Assert.Equal(1m, Math.Sign(before.S.NetPosition));

        using Sim after = new(before.Config, _ => 0);
        after.S.Restore(before.S.Snapshot());
        after.Engine.AddData(W.Flat(3600, 4500));
        after.Engine.Run();

        // The fresh venue would refuse the reduce-only close, but a close has to be attempted.
        Assert.NotEmpty(after.Exits);
    }
}
