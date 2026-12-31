using System.Text.Json;
using Bytex.Adapters.Okx;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Okx;

public sealed partial class OkxExecutionClientTests
{
    [Fact]
    public async Task Issue4041_Cancel_batch_excludes_other_trade_modes()
    {
        await using Rig rig = new();
        await rig.LoggedInAsync();
        var otherOwner = _strategy;
        var one = rig.Orders.Limit(_pair, OrderSide.Buy, rig.Instrument(_pair).MakeQuantity(0.1m),
            rig.Instrument(_pair).MakePrice(100m), clientOrderId: new ClientOrderId("Own1"));
        var other = new OrderFactory(rig.TradingRuntime.Services.ModuleHostId, otherOwner, rig.TradingRuntime.Clock)
            .Limit(_pair, OrderSide.Buy, one.Quantity, one.Price!.Value, clientOrderId: new ClientOrderId("Other2"));
        TrackedOrders.Accept(one, rig.Client.AccountId, "101");
        TrackedOrders.Accept(other, rig.Client.AccountId, "202");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(one);
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(other);
        object Row(string client, string venue, string mode) => new
        {
            instId = "BTC-USDT", ordType = "limit", clOrdId = client, ordId = venue, tdMode = mode, state = "live",
            side = "buy", sz = "0.1", accFillSz = "0", px = "100", cTime = "1700000000000", uTime = "1700000000000"
        };
        rig.Routes.On("GET", PendingPath, OkxPayloads.Envelope(JsonSerializer.Serialize(new[] {
            Row("Own1", "101", "cash"), Row("Other2", "202", "cross") })))
            .On("POST", CancelBatchPath, OkxPayloads.Envelope("[]"));
        await rig.Client.CancelAllOrdersAsync(new CancelAllOrders(rig.TradingRuntime.Services.ModuleHostId, _strategy,
            _pair, null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);

        using var batch = JsonDocument.Parse(Assert.Single(rig.Server.RequestsTo(CancelBatchPath)).Body);
        var sent = Assert.Single(batch.RootElement.EnumerateArray()).GetRawText();
        Assert.True(sent.Contains("Own1", StringComparison.Ordinal) || sent.Contains("101", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Issue4445_Cancel_batch_excludes_another_strategy()
    {
        await using Rig rig = new();
        await rig.LoggedInAsync();
        var otherOwner = new StrategyId("Second-002");
        var one = rig.Orders.Limit(_pair, OrderSide.Buy, rig.Instrument(_pair).MakeQuantity(0.1m),
            rig.Instrument(_pair).MakePrice(100m), clientOrderId: new ClientOrderId("Own1"));
        var other = new OrderFactory(rig.TradingRuntime.Services.ModuleHostId, otherOwner, rig.TradingRuntime.Clock)
            .Limit(_pair, OrderSide.Buy, one.Quantity, one.Price!.Value, clientOrderId: new ClientOrderId("Other2"));
        TrackedOrders.Accept(one, rig.Client.AccountId, "101");
        TrackedOrders.Accept(other, rig.Client.AccountId, "202");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(one);
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(other);
        object Row(string client, string venue, string mode) => new
        {
            instId = "BTC-USDT", ordType = "limit", clOrdId = client, ordId = venue, tdMode = mode, state = "live",
            side = "buy", sz = "0.1", accFillSz = "0", px = "100", cTime = "1700000000000", uTime = "1700000000000"
        };
        rig.Routes.On("GET", PendingPath, OkxPayloads.Envelope(JsonSerializer.Serialize(new[] {
            Row("Own1", "101", "cash"), Row("Other2", "202", "cash") })))
            .On("POST", CancelBatchPath, OkxPayloads.Envelope("[]"));
        await rig.Client.CancelAllOrdersAsync(new CancelAllOrders(rig.TradingRuntime.Services.ModuleHostId, _strategy,
            _pair, null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);

        using var batch = JsonDocument.Parse(Assert.Single(rig.Server.RequestsTo(CancelBatchPath)).Body);
        var sent = Assert.Single(batch.RootElement.EnumerateArray()).GetRawText();
        Assert.True(sent.Contains("Own1", StringComparison.Ordinal) || sent.Contains("101", StringComparison.Ordinal));
    }

}
