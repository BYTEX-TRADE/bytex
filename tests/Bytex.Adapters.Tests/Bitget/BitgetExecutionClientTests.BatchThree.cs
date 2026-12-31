using System.Text.Json;
using Bytex.Adapters.Bitget;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Common;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Bitget;

public sealed partial class BitgetExecutionClientTests
{
    [Theory]
    [InlineData("canceled")]
    [InlineData("cancelled")]
    [InlineData("rejected")]
    public async Task Issue4621_BatchThree_ReconnectionCannotRepeatTerminalEvents(string status)
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.08m), rig.At(100m));
        await rig.SubmitAsync(order);
        order.Apply(await rig.Sink.NextOrderEventAsync<OrderSubmitted>());
        var push = OfflineVenue.Delegate<Func<JsonElement, Task>>(rig.Client, "HandleOrderUpdateAsync");
        async Task FrameAsync(string state)
        {
            using var doc = JsonDocument.Parse(OrderUpdate(order.ClientOrderId.Value, "1", state));
            await push(doc.RootElement.GetProperty("data")[0]);
            order.Apply(rig.Sink.AllOrderEvents.Last());
        }
        if (status != "rejected") { await FrameAsync("live"); }
        await FrameAsync(status);
        Assert.True(order.IsClosed);
        using var replay = JsonDocument.Parse(OrderUpdate(order.ClientOrderId.Value, "1", status));
        await push(replay.RootElement.GetProperty("data")[0]);
        Assert.Single(rig.Sink.AllOrderEvents, e => e is OrderCanceled or OrderRejected);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue5075_BatchThree_RestFillsNeedPositiveSizeAndPrice(bool futures)
    {
        await using Rig rig = new(futures ? BitgetProductType.UsdtFutures : BitgetProductType.Spot);
        await rig.Client.Instruments.LoadAllAsync(default);
        var samples = new[] { ("empty", 0m, 99m), ("free", 1m, 0m), ("negative", 1m, -1m), ("good", 1m, 99m) };
        var rows = samples.Select(r => futures
            ? (object)new { symbol = "BTCUSDT", orderId = "83", tradeId = r.Item1, baseVolume = r.Item2, price = r.Item3, cTime = 1688888000000L }
            : new { symbol = "BTCUSDT", orderId = "83", tradeId = r.Item1, size = r.Item2, priceAvg = r.Item3, cTime = 1688888000000L });
        string data = futures ? JsonSerializer.Serialize(new { fillList = rows }) : JsonSerializer.Serialize(rows);
        rig.Routes.On("GET", futures ? FuturesFills : SpotFills, BitgetPayloads.Envelope(data));
        var fills = await rig.Client.GenerateFillReportsAsync(null, null, null, null, default);
        Assert.Equal("good", Assert.Single(fills).TradeId.Value);
    }

    [Fact]
    public async Task Issue5245_BatchThree_BadOrderRowsCannotAbortOrPolluteRecovery()
    {
        await using Rig rig = new();
        await rig.Client.Instruments.LoadAllAsync(default);
        var rows = new[] { ("", "1"), ("21", "0"), ("22", "1") }.Select(r => new
        {
            symbol = "BTCUSDT", orderId = r.Item1, clientOid = "C" + r.Item1, size = r.Item2,
            side = "buy", status = "live", orderType = "limit", price = "105",
        });
        rig.Routes.On("GET", SpotOpenOrders, BitgetPayloads.Envelope(JsonSerializer.Serialize(rows)));
        var reports = await rig.Client.GenerateOrderStatusReportsAsync(null, null, null, true, default);
        Assert.Equal("22", Assert.Single(reports).VenueOrderId.Value);
    }
}
