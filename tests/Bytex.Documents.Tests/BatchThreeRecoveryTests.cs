using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

public sealed class BatchThreeRecoveryTests
{
    private static JsonElement Json(string text) => JsonSerializer.Deserialize<JsonElement>(text);

    private const string Grid = """
        {"armed":true,"roundTrips":2,"levels":[{"key":"1","price":80,"size":4,
        "roundTrips":1,"entry":{"id":"a","working":true},"exit":{"id":"b"}}]}
        """;

    [Fact]
    public void Issue4786_BadLevelListCannotReplaceOrPartiallyInstallLevels()
    {
        NodeLevels levels = new();
        levels.Ensure("old").Size = 9;
        foreach (var bad in new[] { "42", """[{"key":"new"},{"key":" "}]""" })
        {
            Assert.Throws<InvalidDataException>(() => levels.Load(Json(bad)));
            Assert.Equal(9m, Assert.Single(levels.All).Size);
            Assert.True(levels.Contains("old"));
        }
        levels.Load(Json(Grid).GetProperty("levels"));
        Assert.Equal("1", Assert.Single(levels.Working).Key);
    }

    [Fact]
    public void Issue4814_TrackedOrderRejectsScalarsBeforeClearingFields()
    {
        TrackedOrder tracker = new() { Id = new("A"), IsWorking = true, FillPrice = 123, PendingSubmitted = true };
        foreach (string bad in new[] { "45", """{"working":true}""", """{"working":true,"id":null}""", """{"working":true,"id":" "}""" })
        {
            Assert.Throws<InvalidDataException>(() => tracker.Load(Json(bad)));
            Assert.Equal("A", tracker.Id?.Value);
            Assert.True(tracker.PendingSubmitted && tracker.IsWorking);
            Assert.Equal(123m, tracker.FillPrice);
        }
        tracker.Load(Json("""{"id":"B"}"""));
        Assert.Equal("B", tracker.Id?.Value);
        Assert.False(tracker.IsWorking);
        Assert.Null(tracker.FillPrice);

        using NodeHarness h = new();
        tracker.Load(new TrackedOrder().Save());
        Assert.Null(tracker.Id);
        var order = h.OrderFactory.Market(h.Market.Id, OrderSide.Buy, h.Market.MakeQuantity(1m));
        tracker.Track(order, 7);
        h.SubmitOrder(order);
        TrackedOrder restored = new();
        restored.Load(tracker.Save());
        restored.Refresh(h);
        Assert.Equal(order.ClientOrderId.Value, restored.Id?.Value);
        Assert.True(restored.IsWorking);

        void CheckOrders(string type, string initial, string damaged)
        {
            var node = (IStatefulNode)h.Create(type);
            node.LoadState(Json(initial));
            var before = node.SaveState();
            Assert.Throws<InvalidDataException>(() => node.LoadState(Json(damaged)));
            Assert.Equal(before.GetRawText(), node.SaveState().GetRawText());
            node.LoadState(before);
            Assert.Equal(before.GetRawText(), node.SaveState().GetRawText());
        }

        CheckOrders("act.ladder",
            """{"position":"p","filled":1,"orders":[{"id":"A","working":true}]}""",
            """{"filled":2,"orders":[{"id":"B"},{"working":true}]}""");
        CheckOrders("act.dca",
            """{"managed":"p","filled":1,"orders":[{"order":{"id":"A","working":true},"price":99}]}""",
            """{"filled":2,"orders":[{"order":{"id":"B"}},{"order":{"working":true}}]}""");
        var legacy = (IStatefulNode)h.Create("act.dca");
        legacy.LoadState(Json("""{"rungs":["A"]}"""));
        Assert.Throws<InvalidDataException>(() => legacy.LoadState(Json("""{"rungs":["B"," "]}""")));
        Assert.Equal("A", Assert.Single(legacy.SaveState().GetProperty("rungs").EnumerateArray()).GetString());
    }

    [Fact]
    public void Issue5005_GridValidatesCountAndClearsOmittedLevels()
    {
        using NodeHarness h = new();
        var grid = (IStatefulNode)h.Create("act.grid");
        grid.LoadState(Json(Grid));
        string initial = grid.SaveState().GetRawText();
        foreach (string bad in new[] { "false", """{"roundTrips":1.5}""", """{"roundTrips":2147483648}""" })
        {
            Assert.Throws<InvalidDataException>(() => grid.LoadState(Json(bad)));
            Assert.Equal(initial, grid.SaveState().GetRawText());
        }
        grid.LoadState(Json("""{"roundTrips":5}"""));
        Assert.Equal(5, grid.SaveState().GetProperty("roundTrips").GetInt32());
        Assert.Empty(grid.SaveState().GetProperty("levels").EnumerateArray());
    }

    [Fact]
    public void Issue5020_LevelClearsBothOmittedTrackersAfterRejectedCounts()
    {
        var level = new NodeLevels().Ensure("1");
        level.Load(Json(Grid).GetProperty("levels")[0]);
        foreach (string bad in new[] { """{"roundTrips":1.5}""", """{"roundTrips":2147483648}""", """{"size":1e100}""" })
        {
            Assert.Throws<InvalidDataException>(() => level.Load(Json(bad)));
            Assert.Equal(80m, level.Price);
            Assert.Equal("a", level.Entry.Id?.Value);
            Assert.Equal("b", level.Exit.Id?.Value);
        }
        level.Load(Json("""{"price":99}"""));
        Assert.Equal(99m, level.Price);
        Assert.False(level.IsWorking);
        Assert.Null(level.Entry.Id);
        Assert.Null(level.Exit.Id);
    }

    [Fact]
    public void GridRecoveryWorkflow_RejectsLateTrackerDamageThenRecoversAndResets()
    {
        using NodeHarness h = new();
        var grid = (IStatefulNode)h.Create("act.grid");
        grid.LoadState(Json(Grid));
        JsonElement saved = grid.SaveState();
        var bad = Json("""{"levels":[{"key":"2"},{"key":"3","exit":{"submittedAt":0.1}}]}""");
        Assert.Throws<InvalidDataException>(() => grid.LoadState(bad));
        Assert.Equal(saved.GetRawText(), grid.SaveState().GetRawText());
        grid.LoadState(Json("""{"levels":[{"key":"1"}]}"""));
        var reset = grid.SaveState().GetProperty("levels")[0];
        Assert.Equal(JsonValueKind.Null, reset.GetProperty("entry").GetProperty("id").ValueKind);
        Assert.Equal(JsonValueKind.Null, reset.GetProperty("exit").GetProperty("id").ValueKind);
        grid.LoadState(Json("{}"));
        Assert.Empty(grid.SaveState().GetProperty("levels").EnumerateArray());
        grid.LoadState(saved);
        Assert.Equal(saved.GetRawText(), grid.SaveState().GetRawText());
    }

    [Theory]
    [InlineData("flow.latch", "{\"on\":true}", "{\"on\":1}")]
    [InlineData("cond.once", "{\"fired\":true}", "{\"fired\":\"no\"}")]
    [InlineData("level.prevBar", "[]", "[false]")]
    public void Issue4808_RejectsNullOrMalformedNodeStateAtomically(string type, string initial, string damaged)
    {
        using NodeHarness h = new();
        var node = (IStatefulNode)h.Create(type);
        node.LoadState(Json(initial));
        if (node is IBarObserver observer) { observer.OnBar(h.Candle(1, 100)); }
        var state = node.SaveState();
        foreach (var text in new[] { "null", damaged })
        {
            Assert.Throws<InvalidDataException>(() => node.LoadState(Json(text)));
            Assert.Equal(state.GetRawText(), node.SaveState().GetRawText());
        }
        node.LoadState(state);
        Assert.Equal(state.GetRawText(), node.SaveState().GetRawText());
    }

    [Fact]
    public void Issue5296_DamagedExitCannotReplaceExistingProtection()
    {
        using NodeHarness h = new();
        var node = (IStatefulNode)h.Create("risk.exit");
        node.LoadState(Json("""{"managed":"p","stopOrder":"A","stop":99}"""));
        var original = node.SaveState();
        foreach (string bad in new[] { "1", """{"managed":" "}""", """{"managed":"p2","stopOrder":" "}""", """{"managed":"p3","target":1e70}""" })
        {
            Assert.Throws<InvalidDataException>(() => node.LoadState(Json(bad)));
            Assert.Equal(original.GetRawText(), node.SaveState().GetRawText());
        }
        node.LoadState(original);
        Assert.Equal("A", node.SaveState().GetProperty("stopOrder").GetString());
    }

    [Fact]
    public void Issue5301_AfterBarsPreservesAnchorOnInvalidNumber()
    {
        using NodeHarness h = new();
        var node = h.Create("cond.time.afterBars", new { bars = 3 });
        h.Eval(node, 4, new() { ["since"] = true });
        var stateful = (IStatefulNode)node;
        var anchor = stateful.SaveState();
        foreach (string bad in new[] { "1.25", "9223372036854775808" })
        {
            Assert.Throws<InvalidDataException>(() => stateful.LoadState(Json(bad)));
            Assert.Equal(4, stateful.SaveState().GetInt64());
        }
        stateful.LoadState(Json("null"));
        Assert.Equal(false, h.Eval(node, 8)["out"]);
        stateful.LoadState(anchor);
        Assert.Equal(4m, h.Eval(node, 8)["elapsed"]);
    }
}
