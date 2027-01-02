using System.Text.Json;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;

namespace Bytex.Adapters.Tests.Kraken;

public sealed partial class KrakenExecutionClientTests
{
    [Fact]
    public async Task Issue5588_Reconnect_requests_the_missed_trade_and_books_it_once()
    {
        await using SpotRig rig = await new SpotRig().ConnectAsync();
        var order = rig.Orders.Limit(_btc, OrderSide.Buy, rig.Instrument.MakeQuantity(0.5m), rig.Instrument.MakePrice(50_000m));
        await rig.SubmitAsync(order);
        order.Apply(await rig.Sink.NextOrderEventAsync());
        order.Apply(await rig.Sink.NextOrderEventAsync());
        Assert.Equal("connected", await rig.Sink.NextConnectionEventAsync());
        rig.Session.Drop();

        string trade = KrakenPayloads.Fill(Form(rig.LastOrder())["cl_ord_id"], "0.2", "50000", "0.8");
        WsSession reconnect = await rig.Server.NextSessionAsync().WaitAsync(Wait.Timeout);
        using JsonDocument sub = JsonDocument.Parse(await reconnect.ReceiveTextAsync(Wait.Timeout));
        JsonElement args = sub.RootElement.GetProperty("params");
        Assert.Equal("executions", args.GetProperty("channel").GetString());
        Assert.True(args.GetProperty("snap_orders").GetBoolean());
        Assert.True(args.TryGetProperty("snap_trades", out var snap) && snap.GetBoolean());

        Assert.StartsWith("disconnected", await rig.Sink.NextConnectionEventAsync(), StringComparison.Ordinal);
        Assert.False(rig.Client.IsConnected);
        await rig.SubmitAsync(rig.Orders.Market(_btc, OrderSide.Buy, rig.Instrument.MakeQuantity(0.1m)));
        Assert.IsType<OrderRejected>(await rig.Sink.NextOrderEventAsync());
        Assert.Single(rig.Server.RequestsTo("/0/private/AddOrder"));

        await reconnect.SendTextAsync(trade.Replace("\"update\"", "\"snapshot\"", StringComparison.Ordinal));
        var recovered = Assert.IsType<OrderFilled>(await rig.Sink.NextOrderEventAsync());
        Assert.Equal(order.ClientOrderId, recovered.ClientOrderId);
        order.Apply(recovered);
        Assert.Equal(0.2m, order.FilledQuantity.Value);
        Assert.Equal("connected", await rig.Sink.NextConnectionEventAsync());
        await reconnect.SendTextAsync(trade);
        await reconnect.SendTextAsync(KrakenPayloads.Execution(order.ClientOrderId.Value, "canceled"));
        Assert.IsType<OrderCanceled>(await rig.Sink.NextOrderEventAsync());
        Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderFilled>());
        await rig.SubmitAsync(rig.Orders.Market(_btc, OrderSide.Buy, rig.Instrument.MakeQuantity(0.1m)));
        Assert.Equal(2, rig.Server.RequestsTo("/0/private/AddOrder").Count);
    }

    [Fact]
    public async Task Issue5588_An_unidentified_fill_cannot_mark_recovery_complete()
    {
        await using SpotRig rig = await new SpotRig().ConnectAsync();
        await rig.Sink.NextAccountStateAsync();
        var order = rig.Orders.Limit(_btc, OrderSide.Buy, rig.Instrument.MakeQuantity(0.5m), rig.Instrument.MakePrice(50_000m));
        await rig.SubmitAsync(order);
        await rig.Sink.NextOrderEventAsync();
        await rig.Sink.NextOrderEventAsync();
        rig.Session.Drop();
        WsSession reconnect = await rig.Server.NextSessionAsync().WaitAsync(Wait.Timeout);
        await reconnect.ReceiveTextAsync(Wait.Timeout);
        var trade = KrakenPayloads.Fill(Form(rig.LastOrder())["cl_ord_id"], "0.2", "50000", "0.8")
            .Replace("\"update\"", "\"snapshot\"", StringComparison.Ordinal);
        await reconnect.SendTextAsync(trade.Replace("TRADE-1", "", StringComparison.Ordinal));
        // A later frame on this socket proves the faulty snapshot was processed.
        await reconnect.SendTextAsync("""{"channel":"balances","type":"update","data":[]}""");
        await rig.Sink.NextAccountStateAsync();
        Assert.False(rig.Client.IsConnected);
        Assert.Empty(rig.Sink.AllOrderEvents.OfType<OrderFilled>());
        await reconnect.SendTextAsync(trade);
        Assert.Equal("TRADE-1", (await rig.Sink.NextOrderEventAsync<OrderFilled>()).TradeId.Value);
    }

    [Fact]
    public async Task Issue5588_A_full_snapshot_backfills_the_gap_and_deduplicates_an_overlapping_trade()
    {
        await using SpotRig rig = await new SpotRig().ConnectAsync();
        var order = rig.Orders.Limit(_btc, OrderSide.Buy, rig.Instrument.MakeQuantity(0.5m), rig.Instrument.MakePrice(50_000m));
        await rig.SubmitAsync(order);
        order.Apply(await rig.Sink.NextOrderEventAsync());
        order.Apply(await rig.Sink.NextOrderEventAsync());
        rig.TradingRuntime.TradingRuntime.Cache.UpdateOrder(order);
        rig.Routes.On("POST", "/0/private/TradesHistory", KrakenPayloads.Envelope("""
            {"trades":{
              "TRADE-1":{"ordertxid":"@id","pair":"BTC/USD","time":1790359842,"type":"buy","ordertype":"limit","price":"50000","fee":"0.80","vol":"0.2"},
              "OLDER":{"ordertxid":"@id","pair":"BTC/USD","time":1790359841,"type":"buy","ordertype":"limit","price":"50000","fee":"0.40","vol":"0.1"}
            },"count":2}
            """.Replace("@id", order.VenueOrderId!.Value.Value, StringComparison.Ordinal)));
        rig.Session.Drop();
        WsSession reconnect = await rig.Server.NextSessionAsync().WaitAsync(Wait.Timeout);
        await reconnect.ReceiveTextAsync(Wait.Timeout);
        using var trade = JsonDocument.Parse(KrakenPayloads.Fill(Form(rig.LastOrder())["cl_ord_id"], "0.2", "50000", "0.8"));
        string row = trade.RootElement.GetProperty("data")[0].GetRawText();
        var others = Enumerable.Range(1, 49).Select(i => JsonSerializer.Serialize(new
        {
            exec_type = "trade", exec_id = "outside-" + i, order_id = "outside-" + i,
        }));
        await reconnect.SendTextAsync("{\"channel\":\"executions\",\"type\":\"snapshot\",\"data\":["
            + string.Join(",", others.Append(row)) + "]}");
        await reconnect.SendTextAsync(KrakenPayloads.Execution(order.ClientOrderId.Value, "canceled"));

        var older = await rig.Sink.NextOrderEventAsync<OrderFilled>();
        Assert.Equal("OLDER", older.TradeId.Value);
        order.Apply(older);
        var overlap = await rig.Sink.NextOrderEventAsync<OrderFilled>();
        Assert.Equal("TRADE-1", overlap.TradeId.Value);
        order.Apply(overlap);
        Assert.IsType<OrderCanceled>(await rig.Sink.NextOrderEventAsync());
        Assert.Equal(0.3m, order.FilledQuantity.Value);
        Assert.Single(rig.Server.RequestsTo("/0/private/TradesHistory"));
    }
}
