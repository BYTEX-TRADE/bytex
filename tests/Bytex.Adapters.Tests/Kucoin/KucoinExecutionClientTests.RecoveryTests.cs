using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Kucoin;

public sealed partial class KucoinExecutionClientTests
{
    [Fact]
    public async Task Issue4107_Cancel_all_targets_only_orders_of_the_requesting_strategy()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var runtime = rig.TradingRuntime;
        var owner = new StrategyId("First-001");
        foreach (var (strategy, client, venue) in new[] { (owner, "FirstOrder", "101"), (new StrategyId("Other-002"), "OtherOrder", "202") })
        {
            var factory = new OrderFactory(runtime.Services.ModuleHostId, strategy, runtime.Clock);
            var order = factory.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(0.05m), rig.Px(85000m), clientOrderId: new ClientOrderId(client));
            TrackedOrders.Accept(order, rig.Client.AccountId, venue);
            runtime.TradingRuntime.Cache.AddOrder(order);
            var stop = factory.StopMarket(rig.Instrument.Id, OrderSide.Buy, rig.Qty(0.05m), rig.Px(85000m), clientOrderId: new ClientOrderId(client + "Stop"));
            TrackedOrders.Accept(stop, rig.Client.AccountId, venue + "5");
            runtime.TradingRuntime.Cache.AddOrder(stop);
        }
        int before = rig.Server.Requests.Count;
        await rig.Client.CancelAllOrdersAsync(new CancelAllOrders(runtime.Services.ModuleHostId, owner, rig.Instrument.Id,
            null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);

        var requests = rig.Server.Requests.Skip(before).Where(r => r.Method == "DELETE").ToArray();
        Assert.Equal(2, requests.Length);
        string transmitted = string.Join(" ", requests.Select(r => r.Path + r.Body + r.RawQuery));
        Assert.Contains("FirstOrderStop", transmitted, StringComparison.Ordinal);
        Assert.Contains("/stop-order/", transmitted, StringComparison.Ordinal);
        Assert.True(transmitted.Contains("FirstOrder", StringComparison.Ordinal) || transmitted.Contains("101", StringComparison.Ordinal));
        Assert.DoesNotContain("OtherOrder", transmitted, StringComparison.Ordinal);
        Assert.DoesNotContain("202", transmitted, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Issue3505_An_order_update_with_only_the_venue_id_reaches_the_adopted_order()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(0.02m), rig.Px(100m));
        TrackedOrders.Accept(order, rig.Client.AccountId, "417");
        rig.Track(order);
        await rig.Session.SendTextAsync("""
            {"type":"message","topic":"/spotMarket/tradeOrdersV2","data":{"type":"canceled","status":"done","orderId":"417","clientOid":"","ts":1700000000000000000}}
            """);

        var canceled = await rig.Sink.NextOrderEventAsync<OrderCanceled>();
        Assert.Equal(order.ClientOrderId, canceled.ClientOrderId);
    }

    [Fact]
    public async Task Issue3977_Missing_metadata_does_not_consume_the_trade_id()
    {
        await using Rig rig = await new Rig(loadAll: false).ConnectAsync();
        var pair = MarketKey.Parse("bx-market:v2/KUCOIN/ALT-USDT");
        var order = rig.Track(rig.Orders.Limit(pair, OrderSide.Buy, rig.Qty(1m), rig.Px(100m)));
        var match = KucoinPayloads.OrderChange(order.ClientOrderId.Value, "match", "match",
            ",\"tradeId\":\"once\",\"matchPrice\":\"100\",\"matchSize\":\"0.2\"");
        await rig.Session.SendTextAsync(match);
        await rig.Session.SendTextAsync(KucoinPayloads.OrderChange(order.ClientOrderId.Value, "canceled", "done"));
        await rig.Sink.NextOrderEventAsync<OrderCanceled>();
        rig.TradingRuntime.TradingRuntime.Cache.AddInstrument(new CurrencyPair(new InstrumentSpec
        {
            Id = pair, RawSymbol = new Symbol("ALT-USDT"), AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot, BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USDT,
            PricePrecision = 2, SizePrecision = 2, PriceIncrement = new Price(0.01m, 2), SizeIncrement = new Quantity(0.01m, 2)
        }));
        await rig.Session.SendTextAsync(match);
        Assert.Equal("once", (await rig.Sink.NextOrderEventAsync<OrderFilled>()).TradeId.Value);
    }
}
