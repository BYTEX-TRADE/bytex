using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

public sealed class LevelBoundaryTests
{
    private static NodeHarness Started()
    {
        NodeHarness h = new();
        h.OnSubmit = order =>
        {
            order.Apply(new OrderAccepted(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                new VenueOrderId("ack-" + order.ClientOrderId.Value), new AccountId("SIM-001"), Guid.NewGuid(), default, default));
            h.Store.UpdateOrder(order);
        };
        return h;
    }

    private static Dictionary<string, object?> Command(decimal from = 90m) => new()
    {
        ["enable"] = true, ["trigger"] = true, ["from"] = from, ["to"] = from + 10m, ["quantity"] = 2m,
    };

    [Theory]
    [InlineData("act.dca")]
    [InlineData("act.ladder")]
    public void Count_a_completed_level_once_across_partial_fills(string type)
    {
        using NodeHarness h = Started();
        h.Open(1m, 100m);
        var settings = new { levels = 2, count = 2, firstStep = new { unit = "percent", value = 1m } };
        var node = h.Create(type, settings);
        h.Eval(node, 1, Command());
        Assert.Equal(2, h.Orders.Count);
        Order order = h.Orders[0];
        h.Execute(node, order, .4m, 90m);
        Assert.Equal(0m, h.Eval(node, 2)["filledCount"]);
        h.Execute(node, order, .6m, 90m);
        Assert.Equal(1m, h.Eval(node, 3)["filledCount"]);
        Assert.Equal(1m, h.Eval(node, 4)["filledCount"]);
    }

    [Theory]
    [InlineData("act.dca")]
    [InlineData("act.ladder")]
    public void Restart_preserves_the_outstanding_level_and_completed_count(string type)
    {
        using NodeHarness h = Started();
        h.Open(1m, 100m);
        var settings = new { levels = 2, count = 2, firstStep = new { unit = "percent", value = 1m } };
        var node = h.Create(type, settings);
        h.Eval(node, 1, Command());
        h.Execute(node, h.Orders[0], 1m, 99m);
        h.Eval(node, 2);
        node = h.Restart(node, type, settings);
        var result = h.Eval(node, 3, Command());
        Assert.Equal(1m, result["filledCount"]);
        Assert.Equal(true, result["working"]);
        Assert.Equal(2, h.Orders.Count);
        if (type == "act.dca")
        {
            Assert.Equal(h.Orders[1].Price, result["nextPrice"]);
        }
    }

    [Fact]
    public void Next_safety_price_advances_and_old_rungs_are_cancelled_on_replacement()
    {
        using NodeHarness h = Started();
        var p = h.Open(1m, 100m);
        var node = h.Create("act.dca", new { count = 2, firstStep = new { unit = "percent", value = 1m } });
        h.Eval(node, 1, Command());
        h.Execute(node, h.Orders[0], 1m, 99m);
        var next = h.Eval(node, 2);
        Assert.Equal(98.5m, Assert.IsType<Price>(next["nextPrice"]).Value);
        h.Change(p, -1m, 100m);
        h.Open(1m, 105m);
        Assert.Equal(false, h.Eval(node, 3)["working"]);
        Assert.Same(h.Orders[1], Assert.Single(h.Canceled));
    }

    [Fact]
    public void A_rejected_safety_order_does_not_consume_the_budget_for_later_rungs()
    {
        using NodeHarness h = Started();
        h.Open(1m, 100m);
        var node = h.Create("act.dca", new { count = 2, firstStep = new { value = 1m }, maxTotalSize = 2m, volumeScale = 1m });
        var accept = h.OnSubmit!;
        h.OnSubmit = order =>
        {
            if (h.Orders.Count != 1)
            {
                accept(order);
                return;
            }

            var reject = new OrderRejected(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                new AccountId("SIM-001"), "post only", Guid.NewGuid(), default, default);
            order.Apply(reject);
            h.Store.UpdateOrder(order);
            ((IOrderEventObserver)node).OnOrderEvent(reject);
        };
        var result = h.Eval(node, 1, Command());
        Assert.Equal(2, h.Orders.Count);
        Assert.Equal(1m, result["remaining"]);
        Assert.Equal(98.5m, Assert.IsType<Price>(result["nextPrice"]).Value);
    }

    [Fact]
    public void Grid_turns_over_only_after_complete_entry_and_exit()
    {
        using NodeHarness h = Started();
        var grid = h.Create("act.grid", new { levels = 2, sizePerLevel = 1m });
        h.Eval(grid, 1, Command());
        h.Execute(grid, h.Orders[1], .5m, 100m);
        Assert.Equal(false, h.Eval(grid, 2, Command())["filled"]);
        Assert.Equal(2, h.Orders.Count);
        h.Execute(grid, h.Orders[1], .5m, 100m);
        Assert.Equal(true, h.Eval(grid, 3, Command())["filled"]);
        Assert.Equal(3, h.Orders.Count);
        h.Execute(grid, h.Orders[2], .5m, 100.5m);
        Assert.Equal(0m, h.Eval(grid, 4, Command())["roundTrips"]);
        Assert.Equal(3, h.Orders.Count);
        h.Execute(grid, h.Orders[2], .5m, 100.5m);
        Assert.Equal(1m, h.Eval(grid, 5, Command())["roundTrips"]);
        Assert.Equal(4, h.Orders.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Closed_grid_orders_are_removed_even_after_restart(bool exit)
    {
        using NodeHarness h = Started();
        var settings = new { levels = 2, sizePerLevel = 1m };
        var grid = h.Create("act.grid", settings);
        h.Eval(grid, 1, Command());
        if (exit)
        {
            h.Execute(grid, h.Orders[1], 1m, 100m);
            h.Eval(grid, 2, Command());
        }

        var recovered = h.Restart(grid, "act.grid", settings);
        h.Cancel(grid, h.Orders[0]);
        h.Cancel(grid, h.Orders[^1]);
        var result = h.Eval(recovered, 3, Command());
        Assert.Equal(0m, result["levels"]);
        Assert.Equal(false, result["armed"]);
        Assert.Equal(2m, h.Eval(recovered, 4, Command())["levels"]);
    }

    [Fact]
    public void Leaving_a_phase_cancels_the_grid_and_allows_a_different_range()
    {
        using NodeHarness h = Started();
        var grid = h.Create("act.grid", new { levels = 2, sizePerLevel = 1m });
        h.Eval(grid, 1, Command());
        var phases = Assert.IsAssignableFrom<IPhaseAware>(grid);
        phases.OnPhaseExited();
        Assert.Equal(h.Orders, h.Canceled);
        phases.OnPhaseEntered();
        h.Eval(grid, 2, Command(110m));
        Assert.Equal(4, h.Orders.Count);
        Assert.Equal(110m, h.Orders[2].Price?.Value);
    }

    [Fact]
    public void Scale_out_recovers_a_fill_observed_only_by_the_cache()
    {
        using NodeHarness h = Started();
        h.Open(2m, 100m);
        var original = h.Create("act.scaleOut");
        h.Eval(original, 1, Command());
        var restored = h.Restart(original, "act.scaleOut");
        h.Execute(original, Assert.Single(h.Orders), 1m, 100m);
        Assert.Equal(true, h.Eval(restored, 2)["filled"]);
        Assert.Equal(false, h.Eval(restored, 3)["filled"]);
    }

    [Fact]
    public void Restored_scale_out_avoids_a_second_in_flight_reduction()
    {
        using NodeHarness h = Started();
        h.Open(2m, 100m);
        var node = h.Create("act.scaleOut");
        h.Eval(node, 1, Command());
        var restored = h.Restart(node, "act.scaleOut");
        h.Eval(restored, 2, Command());
        Order order = Assert.Single(h.Orders);
        h.Execute(restored, order, 1m, 100m);
        Assert.Equal(true, h.Eval(restored, 3)["filled"]);
        h.Eval(restored, 4, Command());
        Assert.Equal(2, h.Orders.Count);
    }

    [Theory]
    [InlineData("0.00002", "0")]
    [InlineData("0.0004", "10")]
    public void Ladder_is_not_placed_when_its_levels_are_below_the_instrument_minimum(string total, string minNotional)
    {
        // Four levels of 0.000005 BTC on a market that takes 0.00001 at least, or four levels of 0.0001 BTC worth 9 to
        // 10 USDT where 10 is the least an order may be worth: the total passes, the levels do not.
        Instrument btc = Fixtures.BtcUsdt();
        Instrument market = new CurrencyPair(new InstrumentSpec
        {
            Id = btc.Id,
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            PricePrecision = 2,
            SizePrecision = 6,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.000001m, 6),
            MinQuantity = new Quantity(0.00001m, 6),
            MinNotional = Dec(minNotional) > 0m ? new Money(Dec(minNotional), Currencies.USDT) : null,
            MakerFee = 0.001m,
            TakerFee = 0.001m,
        });
        using NodeHarness h = new(market);
        var node = h.Create("act.ladder", new { levels = 4, sizing = new { mode = "fixed", value = Dec(total) } });
        var v = h.Eval(node, 1, new() { ["trigger"] = true, ["from"] = 90_000m, ["to"] = 100_000m });
        Assert.Empty(h.Orders);
        Assert.Equal(false, v["submitted"]);
    }

    private static decimal Dec(string value) => decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
