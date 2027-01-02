using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Adapters.Tests.Kraken;

public sealed partial class KrakenExecutionClientTests
{
    [Fact]
    public async Task Issue5584_Generated_client_id_round_trips_through_status_fill_amend_and_cancel()
    {
        await using SpotRig rig = await new SpotRig().ConnectAsync();
        var order = rig.Orders.Limit(_btc, OrderSide.Buy, rig.Instrument.MakeQuantity(0.5m), rig.Instrument.MakePrice(49_000m));
        await rig.SubmitAsync(order);
        await rig.Sink.NextOrderEventAsync();
        await rig.Sink.NextOrderEventAsync();
        var client = order.ClientOrderId;
        string wire = Form(rig.LastOrder())["cl_ord_id"];
        Assert.True(client.Value.Length > 18);
        Assert.True(Guid.TryParseExact(wire, "N", out _) || Guid.TryParseExact(wire, "D", out _));

        rig.Routes.On("POST", "/0/private/OpenOrders", KrakenPayloads.Envelope("""
            {"open":{"A1":{"cl_ord_id":"@wire","status":"open","opentm":1790359841.13,"descr":{"pair":"BTC/USD","type":"buy","ordertype":"limit","price":"49000.0"},"vol":"0.5","vol_exec":"0.2","price":"49000.0"}}}
            """.Replace("@wire", wire, StringComparison.Ordinal)));
        var status = Assert.Single(await rig.Client.GenerateOrderStatusReportsAsync(_btc, null, null, true, CancellationToken.None));
        Assert.Equal(client, status.ClientOrderId);

        await rig.Session.SendTextAsync(KrakenPayloads.Fill(wire, "0.2", "49000", "0.8"));
        Assert.Equal(client, Assert.IsType<OrderFilled>(await rig.Sink.NextOrderEventAsync()).ClientOrderId);
        await rig.Client.ModifyOrderAsync(new ModifyOrder(
            rig.TradingRuntime.Services.ModuleHostId, _strategy, _btc, client, null,
            rig.Instrument.MakeQuantity(0.45m), null, null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        Assert.Equal(wire, Form(Assert.Single(rig.Server.RequestsTo("/0/private/AmendOrder")))["cl_ord_id"]);

        await rig.Client.CancelOrderAsync(new CancelOrder(rig.TradingRuntime.Services.ModuleHostId, _strategy,
            _btc, client, null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        Assert.Equal(wire, Form(Assert.Single(rig.Server.RequestsTo("/0/private/CancelOrder")))["cl_ord_id"]);
    }

    [Fact]
    public async Task Issue5584_A_new_connection_restores_local_identity_without_a_remembered_txid()
    {
        await using SpotRig first = await new SpotRig().ConnectAsync();
        var order = first.Orders.Limit(_btc, OrderSide.Buy, first.Instrument.MakeQuantity(0.5m), first.Instrument.MakePrice(49_000m));
        await first.SubmitAsync(order);
        string wire = Form(first.LastOrder())["cl_ord_id"];
        Assert.Null(order.VenueOrderId);
        await using SpotRig restored = new();
        restored.TradingRuntime.TradingRuntime.Cache.AddOrder(order);
        await restored.ConnectAsync();
        string longUuid = Guid.Parse(wire).ToString("D");
        restored.Routes.On("POST", "/0/private/OpenOrders", KrakenPayloads.Envelope("""
            {"open":{"A1":{"cl_ord_id":"@wire","status":"open","opentm":1790359841.13,"descr":{"pair":"BTC/USD","type":"buy","ordertype":"limit","price":"49000.0"},"vol":"0.5","vol_exec":"0.2","price":"49000.0"}}}
            """.Replace("@wire", longUuid, StringComparison.Ordinal)));
        var status = Assert.Single(await restored.Client.GenerateOrderStatusReportsAsync(_btc, null, null, true, CancellationToken.None));
        Assert.Equal(order.ClientOrderId, status.ClientOrderId);
        await restored.Session.SendTextAsync(KrakenPayloads.Fill(longUuid, "0.2", "49000", "0.8"));
        Assert.Equal(order.ClientOrderId, (await restored.Sink.NextOrderEventAsync<OrderFilled>()).ClientOrderId);
    }

    [Theory]
    [InlineData("LOCAL-1")]
    [InlineData("123456789012345678")]
    [InlineData("12345678-9abc-4def-b012-3456789abcde")]
    [InlineData("123456789abc4defb0123456789abcde")]
    public async Task Issue5584_Venue_compatible_customer_ids_are_preserved(string id)
    {
        await using SpotRig rig = await new SpotRig().ConnectAsync();
        await rig.Client.CancelOrderAsync(new CancelOrder(rig.TradingRuntime.Services.ModuleHostId, _strategy,
            _btc, new ClientOrderId(id), null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        Assert.Equal(id, Form(Assert.Single(rig.Server.RequestsTo("/0/private/CancelOrder")))["cl_ord_id"]);
    }
}
