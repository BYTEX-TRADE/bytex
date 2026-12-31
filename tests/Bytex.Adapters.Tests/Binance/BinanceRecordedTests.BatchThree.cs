using System.Text.Json;
using Bytex.Adapters.Binance;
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

namespace Bytex.Adapters.Tests.Binance;

public sealed partial class BinanceRecordedTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue4319_BatchThree_MissingOrderRejectsThroughPolicyAndDirectly(bool policy)
    {
        using Fixture f = new(Usd);
        ModifyOrder request = new(f.Runtime.Services.ModuleHostId, _strategy, f.Key, new ClientOrderId("missing"),
            new VenueOrderId("193"), null, f.Instrument.MakePrice(95m), null, f.Client.ClientId, Guid.NewGuid(), _now);
        List<OrderEvent> events = [];
        if (policy)
        {
            var runtime = f.Runtime.TradingRuntime;
            runtime.MessageBus.Subscribe(Topics.OrderEvents(_strategy), value => events.Add((OrderEvent)value));
            runtime.MessageBus.Send(Endpoints.OrderPolicyExecute, request);
        }
        else
        {
            await f.Client.ModifyOrderAsync(request, default);
            events.AddRange(f.Sink.AllOrderEvents);
        }

        Assert.Empty(f.Calls);
        var rejection = Assert.IsType<OrderModifyRejected>(Assert.Single(events));
        Assert.Equal((request.StrategyId, request.MarketKey, request.ClientOrderId, request.VenueOrderId),
            (rejection.StrategyId, rejection.MarketKey, rejection.ClientOrderId, rejection.VenueOrderId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue4665_BatchThree_FuturesAmendEventsRetainIdentity(bool refused)
    {
        using Fixture f = new(Usd);
        var order = f.Add();
        f.Reply = _ => refused ? throw new InvalidDataException("venue refusal") : """{"orderId":28}""";
        await f.Client.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, _strategy, f.Key, order.ClientOrderId, null,
            null, f.Instrument.MakePrice(99m), null, null, Guid.NewGuid(), _now), default);
        Assert.Contains("origClientOrderId=", Assert.Single(f.Calls).Query);
        Assert.Collection(f.Sink.AllOrderEvents,
            e => Assert.Equal(order.VenueOrderId, Assert.IsType<OrderPendingUpdate>(e).VenueOrderId),
            e =>
            {
                if (refused) { Assert.Equal(order.VenueOrderId, Assert.IsType<OrderModifyRejected>(e).VenueOrderId); }
                else { Assert.Equal(order.VenueOrderId, Assert.IsType<OrderUpdated>(e).VenueOrderId); }
            });
    }

    [Fact]
    public async Task Issue4959_BatchThree_CancelRefusalRetainsIdentity()
    {
        using Fixture f = new();
        var order = f.Add();
        f.Reply = _ => throw new InvalidDataException("venue refusal");
        await f.Client.CancelOrderAsync(new CancelOrder(order.ModuleHostId, _strategy, f.Key, order.ClientOrderId,
            null, null, Guid.NewGuid(), _now), default);
        Assert.Contains("origClientOrderId=", Assert.Single(f.Calls).Query);
        Assert.Collection(f.Sink.AllOrderEvents,
            e => Assert.Equal(order.VenueOrderId, Assert.IsType<OrderPendingCancel>(e).VenueOrderId),
            e => Assert.Equal(order.VenueOrderId, Assert.IsType<OrderCancelRejected>(e).VenueOrderId));
    }

    [Fact]
    public async Task Issue4987_BatchThree_PositionReportsDistinguishZeroFromRealValues()
    {
        using Fixture f = new(Usd);
        f.Reply = _ => """
            [{"symbol":"BTCUSDT","positionAmt":"1","entryPrice":"0","updateTime":0},
             {"symbol":"BTCUSDT","positionAmt":"-1","entryPrice":"54","updateTime":1688888000000}]
            """;
        var reports = await f.Client.GeneratePositionStatusReportsAsync(f.Key, null, null, default);
        Assert.Equal(new[] { _now, UnixNanos.FromMilliseconds(1688888000000) }, reports.Select(r => r.TsLast));
        Assert.Equal(new decimal?[] { null, 54m }, reports.Select(r => r.AvgPxOpen));
    }

    [Theory]
    [InlineData(true, "", "USDT")]
    [InlineData(true, null, "USDT")]
    [InlineData(true, "BTC", "BTC")]
    [InlineData(false, "", "USDT")]
    [InlineData(false, null, "USDT")]
    [InlineData(false, "BTC", "BTC")]
    public async Task Issue5608_BatchThree_FillCommissionFallsBackToQuote(bool stream, string? code, string expected)
    {
        using Fixture f = new();
        f.Add();
        string currency = JsonSerializer.Serialize(code);
        if (stream)
        {
            await Admit(f);
            await f.Account($$"""
                {"e":"executionReport","c":"tracked","x":"TRADE","X":"FILLED","i":28,"E":1234,"n":"0.001",
                 "N":{{currency}},"t":82,"l":"1","L":"100","S":"BUY","o":"LIMIT","m":true}
                """);
            Assert.Equal(expected, Assert.IsType<OrderFilled>(Assert.Single(f.Sink.AllOrderEvents)).Commission.Currency.Code);
        }
        else
        {
            f.Reply = _ => $$"""
                [{"id":83,"orderId":28,"isBuyer":true,"price":"100","qty":"1","commission":"0.001",
                  "commissionAsset":{{currency}},"time":1234,"isMaker":true}]
                """;
            var reports = await f.Client.GenerateFillReportsAsync(f.Key, null, null, null, default);
            Assert.Equal(expected, Assert.Single(reports).Commission.Currency.Code);
        }
    }
}
