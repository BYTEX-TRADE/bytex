using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Xunit;

namespace DepthWedge.Tests;

public sealed class RestartTests
{
    private sealed record Scenario(DepthWedgeConfig Config, Func<decimal, int>? Signal, List<IData> Data);

    // Every scenario is driven by the same signal function for the uninterrupted and the restarted run.
    private static Scenario Get(string name) => name switch
    {
        // Entry pending 0..60, partial fill at 45, position held, hold exit, cooldown, second trade.
        "roundtrip" => new(W.Config(c => c with { MaxHoldMinutes = 3, CooldownMinutes = 2 }),
            s => s % 600 == 0 ? 1 : 0,
            Timeline(W.Flat(0, 900), W.Print(45, 9999.9m, 50m), W.Print(615, 9999.9m, 50m))),
        "shield" => new(W.Config(c => c with { QueueShield = true, CooldownMinutes = 3 }),
            _ => 1,
            Timeline(W.Flat(0, 600), W.Print(75, 10000.0m, 4m), W.Print(315, 10000.0m, 4m))),
        "reversal" => new(W.Config(c => c with { CooldownMinutes = 1 }),
            s => s < 150 ? 1 : -1,
            Timeline(W.Flat(0, 600), W.Print(40, 9999.9m, 50m), W.Print(280, 10000.3m, 50m, AggressorSide.Buyer))),
        "repeg" => new(W.Config(c => c with { EntryTtlMinutes = 5 }),
            s => s == 0 ? 1 : 0,
            // The print at 31 delivers the cancel acknowledgement and leaves the re-peg alert pending.
            Timeline([W.Book(0), .. W.Flat(30, 420, bid: 10010m)], W.Print(31, 10020m, 0.0001m), W.Print(200, 10009.9m, 50m))),
        "gapexit" => new(W.Config(c => c with { EntryMode = "market" }),
            s => s is 0 or 7200 ? 1 : 0,
            [.. W.Flat(0, 90), .. W.Flat(7200, 7350)]),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static List<IData> Timeline(List<IData> books, params IData[] prints) =>
        [.. books.Concat(prints).OrderBy(d => d.EventTime.Value)];

    public static TheoryData<string, int> Splits()
    {
        var data = new TheoryData<string, int>();
        foreach (string name in new[] { "roundtrip", "shield", "reversal", "repeg", "gapexit" })
        {
            int count = Get(name).Data.Count;
            foreach (int split in new[] { 1, 2, 3, 4, 6, 9, 12, 14, count / 2, count - 2 }.Distinct().Where(k => k < count))
            {
                data.Add(name, split);
            }
        }

        return data;
    }

    private static List<string> Outcome(Sim sim) =>
    [
        .. sim.Fills,
        .. sim.Orders.Select(o => FormattableString.Invariant(
            $"{W.Secs(o.CreatedTime)} {o.Side} {o.Type} {o.Quantity.Value:0.####} {o.Price?.Value:0.0} {o.IsReduceOnly} {o.Status}")),
        FormattableString.Invariant($"position {sim.S.NetPosition:0.####} pending {sim.S.HasPendingEntry}"),
    ];

    [Theory]
    [MemberData(nameof(Splits))]
    public void A_fresh_instance_on_the_same_engine_continues_identically(string name, int split)
    {
        Scenario scenario = Get(name);
        using Sim whole = new(scenario.Config, scenario.Signal);
        whole.Feed(scenario.Data);
        using Sim parts = new(scenario.Config, scenario.Signal);
        parts.Feed(scenario.Data.Take(split));
        Scripted old = parts.S;
        parts.Restart();
        Assert.NotSame(old, parts.S);
        parts.Feed(scenario.Data.Skip(split));
        Assert.NotEmpty(whole.Orders);
        Assert.Equal(Outcome(whole), Outcome(parts));
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(whole.S.Counters), System.Text.Json.JsonSerializer.Serialize(parts.S.Counters));
    }

    [Theory]
    [InlineData("roundtrip", 2)]
    [InlineData("roundtrip", 6)]
    [InlineData("shield", 5)]
    [InlineData("repeg", 3)]
    public void Saved_state_round_trips_byte_for_byte(string name, int split)
    {
        Scenario scenario = Get(name);
        using Sim sim = new(scenario.Config, scenario.Signal);
        sim.Feed(scenario.Data.Take(split));
        IDictionary<string, byte[]> saved = sim.S.Snapshot();
        var copy = new Scripted(scenario.Config, scenario.Signal);
        copy.Restore(saved);
        IDictionary<string, byte[]> again = copy.Snapshot();
        Assert.Equal(["execution", "model", "trades"], saved.Keys.Order(StringComparer.Ordinal));
        foreach ((string key, byte[] value) in saved)
        {
            Assert.Equal(value, again[key]);
        }

        Assert.Equal(sim.S.NetPosition, copy.NetPosition);
        Assert.Equal(sim.S.HasPendingEntry, copy.HasPendingEntry);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(239)]
    [InlineData(240)]
    [InlineData(250)]
    public void The_real_model_survives_a_restart_during_warm_up(int split)
    {
        List<IData> data = [.. Enumerable.Range(0, 260).Select(k => (IData)W.Book(30 * k, 10_000m + 0.3m * k,
            bidSize: _ => 3m, askSize: _ => 1m))];
        using Sim whole = new(W.Config(), null);
        whole.Feed(data);
        using Sim parts = new(W.Config(), null);
        parts.Feed(data.Take(split));
        List<int> before = parts.S.Signals;
        parts.Restart();
        parts.Feed(data.Skip(split));
        Assert.Equal(whole.S.Signals, before.Concat(parts.S.Signals));
        Assert.Equal(Outcome(whole), Outcome(parts));
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void Pending_prints_are_part_of_the_saved_state(bool keepTrades, int expectedDifference)
    {
        // Toxic on the book at 30 only if the prints of (0, 30] survive the restart.
        List<IData> data = [W.Book(0, size: 10m), W.Print(10, 10000.0m, 6m), W.Book(30, size: 10m, bidSize: i => i == 4 ? 9m : 10m), W.Book(60)];
        using Sim sim = new(W.Config(c => c with { QueueShield = true }), s => s == 0 ? 1 : 0);
        sim.Feed(data.Take(2));
        IDictionary<string, byte[]> state = sim.S.Snapshot();
        if (!keepTrades)
        {
            state.Remove("trades");
        }

        sim.S.Stop();
        Assert.True(sim.Engine.ModuleHost.RemoveStrategy(sim.Config.StrategyId!.Value));
        var fresh = new Scripted(sim.Config, s => s == 0 ? 1 : 0);
        sim.Engine.AddStrategy(fresh);
        fresh.Restore(state);
        fresh.Start();
        sim.Engine.AddData(data.Skip(2));
        sim.Engine.Run(streaming: true);
        Assert.Equal(1 - expectedDifference, fresh.Counters.ToxicCancels);
    }

    [Fact]
    public void State_restored_after_a_gap_is_flattened_on_the_first_book()
    {
        using Sim sim = new(W.Config(c => c with { EntryMode = "market" }), s => s == 0 ? 1 : 0);
        sim.Feed([W.Book(0), W.Book(30)]);
        IDictionary<string, byte[]> saved = sim.S.Snapshot();
        using Sim later = new(sim.Config, _ => 0);
        later.S.Restore(saved);
        later.Engine.AddData([W.Book(600), W.Book(630)]);
        later.Engine.Run();

        // The fresh venue holds nothing, so the reduce-only close is refused; what matters is that it was sent, once.
        Assert.Equal(1, later.S.Counters.ExitGap);
    }

    [Fact]
    public void Reset_returns_to_a_blank_state()
    {
        using Sim sim = new(W.Config(c => c with { EntryMode = "market" }), s => s == 0 ? 1 : 0);
        sim.Feed([W.Book(0), W.Book(30)]);
        sim.S.Stop();
        sim.S.Reset();
        Assert.Equal(0m, sim.S.NetPosition);
        Assert.False(sim.S.HasPendingEntry);
        Assert.Equal(0, sim.S.Counters.Fills);
    }
}
