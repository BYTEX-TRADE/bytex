using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Orders;
using Xunit;

namespace DepthWedge.Tests;

public sealed class ExitTests
{
    private static Func<decimal, int> Once(int side = 1) => s => s == 0 ? side : 0;

    // A maker entry filled in full at 10000.0 at t=10: a buy under bid 10000.0, or a sell over ask 10000.0.
    private static List<IData> Opened(int side) => side > 0
        ? [W.Book(0), W.Print(10, 9999.9m, 50m)]
        : [W.Book(0, 9999.8m), W.Print(10, 10000.1m, 50m, AggressorSide.Buyer)];

    private static Sim Held(int side, Func<DepthWedgeConfig, DepthWedgeConfig>? change, Func<decimal, int>? signal,
        params IData[] after) => Sim.Run(W.Config(change), signal ?? Once(side), [.. Opened(side), .. after]);

    // side, mid, stopBps, takeBps, expected tag. Entry 10000.0.
    public static TheoryData<int, double, double, double, string?> Bounds => new()
    {
        { 1, 9920.0, 80, 80, "stop" },
        { 1, 9920.1, 80, 80, null },
        { 1, 9900.0, 80, 80, "stop" },
        { 1, 10080.0, 80, 80, "take" },
        { 1, 10079.9, 80, 80, null },
        { 1, 10200.0, 80, 80, "take" },
        { 1, 10200.0, 80, 0, null },
        { -1, 10080.0, 80, 80, "stop" },
        { -1, 10079.9, 80, 80, null },
        { -1, 9920.0, 80, 80, "take" },
        { -1, 9920.1, 80, 80, null },
        { -1, 9800.0, 80, 0, null },
        { 1, 9960.0, 40, 80, "stop" },
        { 1, 9960.1, 40, 80, null },
        { 1, 9880.0, 120, 80, "stop" },
        { 1, 9880.1, 120, 80, null },
        { 1, 10150.0, 80, 150, "take" },
        { 1, 10149.9, 80, 150, null },
        { -1, 10040.0, 40, 150, "stop" },
        { -1, 9850.0, 80, 150, "take" },
        { -1, 9850.1, 80, 150, null },
    };

    [Theory]
    [MemberData(nameof(Bounds))]
    public void Stop_and_take_act_at_their_exact_boundaries(int side, double mid, double stop, double take, string? tag)
    {
        using Sim sim = Held(side, c => c with { StopBps = (decimal)stop, TakeBps = (decimal)take }, null,
            W.Book(30, 9999.9m), W.Mid(60, (decimal)mid), W.Mid(90, (decimal)mid));
        if (tag is null)
        {
            Assert.Empty(sim.Exits);
            Assert.Equal(side * 0.9m, Math.Round(sim.S.NetPosition, 1));
            return;
        }

        Order exit = Assert.Single(sim.Exits);
        Assert.Equal("exit:" + tag, Assert.Single(exit.Tags));
        Assert.Equal((60m, true, OrderType.Market), (W.Secs(exit.CreatedTime), exit.IsReduceOnly, exit.Type));
        Assert.Equal(side > 0 ? OrderSide.Sell : OrderSide.Buy, exit.Side);
        Assert.Equal(0m, sim.S.NetPosition);
    }

    [Theory]
    [InlineData(1, 1, 10.0, 60.0)]
    [InlineData(1, 2, 10.0, 120.0)]
    [InlineData(1, 5, 10.0, 300.0)]
    [InlineData(-1, 5, 10.0, 300.0)]
    [InlineData(1, 1, 29.999999999, 60.0)]
    [InlineData(1, 1, 30.0, 90.0)]
    [InlineData(1, 5, 45.0, 330.0)]
    public void Max_hold_counts_from_the_grid_slot_of_the_fill(int side, int minutes, double fillAt, double exitAt)
    {
        decimal at = (decimal)fillAt;
        List<IData> data = [W.Book(0, 9999.9m + (side > 0 ? 0.1m : -0.1m))];
        data.Add(side > 0 ? W.Print(at, 9999.9m, 50m) : W.Print(at, 10000.1m, 50m, AggressorSide.Buyer));
        data.AddRange(Enumerable.Range(1, 14).Select(k => (IData)W.Book(30 * k, 9999.9m)).Where(b => W.Secs(b.EventTime) > at - 30));
        data = [.. data.OrderBy(d => d.EventTime.Value)];
        using Sim sim = Sim.Run(W.Config(c => c with { MaxHoldMinutes = minutes }), Once(side), data);
        Order exit = Assert.Single(sim.Exits);
        Assert.Equal((decimal)exitAt, W.Secs(exit.CreatedTime));
        Assert.Equal("exit:hold", Assert.Single(exit.Tags));
    }

    [Theory]
    [InlineData(1, true, -1, 1)]
    [InlineData(-1, true, 1, 1)]
    [InlineData(1, false, -1, 0)]
    [InlineData(-1, false, 1, 0)]
    [InlineData(1, true, 0, 0)]
    [InlineData(1, true, 1, 0)]
    [InlineData(-1, true, -1, 0)]
    public void The_opposite_signal_exits_when_enabled(int side, bool enabled, int later, int exits)
    {
        using Sim sim = Held(side, c => c with { ExitOnOpposite = enabled }, s => s == 0 ? side : s == 60 ? later : 0,
            W.Book(30, 9999.9m), W.Book(60, 9999.9m), W.Book(90, 9999.9m));
        Assert.Equal(exits, sim.Exits.Count);
        Assert.Equal(exits, sim.S.Counters.ExitOpposite);
        Assert.Equal(exits == 1 ? 0 : side, Math.Sign(sim.S.NetPosition));
        Assert.Single(sim.Entries);
    }

    [Theory]
    [InlineData(9900.0, "stop")]
    [InlineData(10100.0, "take")]
    [InlineData(10000.0, "hold")]
    public void Price_exits_come_before_the_hold_and_opposite_exits(double mid, string tag)
    {
        using Sim sim = Held(1, c => c with { MaxHoldMinutes = 1 }, s => s == 0 ? 1 : s == 60 ? -1 : 0,
            W.Book(30, 9999.9m), W.Mid(60, (decimal)mid), W.Mid(90, (decimal)mid));
        Assert.Equal("exit:" + tag, Assert.Single(Assert.Single(sim.Exits).Tags));
    }

    [Theory]
    [InlineData(0, 60)] // the first book after the flat one
    [InlineData(1, 90)] // exit decided at 30
    [InlineData(2, 150)]
    [InlineData(5, 330)]
    public void The_cooldown_runs_from_the_exit_decision(int cooldown, int nextEntry)
    {
        // Entry at 0 filled at 10, opposite at 30, then a buy signal on every book.
        using Sim sim = Held(1, c => c with { CooldownMinutes = cooldown }, s => s == 30 ? -1 : 1,
            [.. Enumerable.Range(1, 14).Select(k => (IData)W.Book(30 * k, 9999.9m))]);
        Assert.Equal(nextEntry, W.Secs(sim.Entries[1].CreatedTime));
    }

    [Fact]
    public void A_partly_filled_flatten_is_sent_again_until_flat()
    {
        IData[] data =
        [
            W.Book(0), W.Book(30), .. Enumerable.Range(2, 5).Select(k => W.Book(30 * k, size: 0.01m)), W.Book(210),
        ];
        using Sim sim = Sim.Run(W.Config(c => c with { EntryMode = "market", MaxHoldMinutes = 1 }), Once(), data);
        Assert.Equal(0m, sim.S.NetPosition);
        Assert.Equal(1, sim.S.Counters.ExitHold);
        Assert.True(sim.S.Counters.ExitRetries >= 1);
        Assert.All(sim.Exits, e => Assert.True(e.IsReduceOnly));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void An_exit_on_an_empty_book_is_retried_when_the_book_returns(int side)
    {
        using Sim sim = Held(side, c => c with { MaxHoldMinutes = 1 }, null,
            W.Book(30), W.Book(60, levels: 0), W.Book(90, levels: 0), W.Book(120), W.Book(150));
        Assert.Equal(0m, sim.S.NetPosition);
    }
}
