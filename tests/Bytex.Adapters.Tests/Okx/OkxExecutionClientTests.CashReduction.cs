using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bytex.Adapters.Okx;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Okx;

public sealed partial class OkxExecutionClientTests
{
    // Match the cash rejection at the signed HTTP boundary. Both HTTP and WS point at Rig's loopback server.
    private static void CaptureOrders(Rig rig) =>
        rig.Routes.On("POST", OrderPath, request =>
        {
            var json = Body(request);
            string id = json.GetProperty("clOrdId").GetString()!;
            if (json.GetProperty("tdMode").GetString() == "cash" && json.TryGetProperty("reduceOnly", out _))
            {
                return StubResponse.Json("""{"code":"1","data":[{"sCode":"51205","sMsg":"Reduce Only is not available."}]}""");
            }
            return StubResponse.Json(OkxPayloads.OrderPlaced(id));
        });

    private static JsonElement SignedOrder(Rig rig, Order order)
    {
        RecordedRequest request = Assert.Single(rig.Server.RequestsTo(OrderPath));
        Assert.Equal("POST", request.Method);
        Assert.Empty(request.RawQuery);
        string signed = request.Header(OkxVenue.HeaderTimestamp) + "POST" + OrderPath + request.Body;
        byte[] digest = HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(signed));
        Assert.Equal(Convert.ToBase64String(digest), request.Header(OkxVenue.HeaderSign));
        var json = Body(request);
        Assert.Equal(order.ClientOrderId.Value, json.GetProperty("clOrdId").GetString());
        Assert.Same(order, rig.TradingRuntime.TradingRuntime.Cache.Order(order.ClientOrderId));
        return json;
    }

    private static Position OpenCashHolding(Rig rig, bool otherOwner = false)
    {
        var pair = rig.Instrument(_pair);
        var fill = new OrderFilled(rig.TradingRuntime.Services.ModuleHostId, _strategy, _pair,
            new ClientOrderId("entry4684"), new VenueOrderId("538"), otherOwner ? new AccountId("OKX-OTHER") : rig.Client.AccountId,
            new TradeId("trade538"), new PositionId("holding4684"), OrderSide.Buy, OrderType.Market,
            pair.MakeQuantity(1m), pair.MakePrice(50000m), pair.QuoteCurrency,
            new Money(0.01m, pair.BaseCurrency!), LiquiditySide.Taker, Guid.NewGuid(), TestTradingRuntime.Now, TestTradingRuntime.Now);
        var position = new Position(pair, fill);
        rig.TradingRuntime.TradingRuntime.Cache.AddPosition(position);
        return position;
    }

    private static async Task SubmitExit(Rig rig, Order order, PositionId? target)
    {
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order, target);
        var submit = new SubmitOrder(order.ModuleHostId, order.StrategyId, order, target, null, null, Guid.NewGuid(), TestTradingRuntime.Now);
        await rig.Client.SubmitOrderAsync(submit, CancellationToken.None).WaitAsync(Wait.Timeout);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Issue4684_Cash_exit_retains_local_intent_and_sends_the_net_base_quantity(bool limit, bool demo)
    {
        await using Rig rig = new(demo: demo);
        await rig.LoggedInAsync();
        CaptureOrders(rig);
        Position holding = OpenCashHolding(rig);
        Assert.Equal(0.99m, holding.Quantity.Value);
        var pair = rig.Instrument(_pair);
        Order exit = limit
            ? rig.Orders.Limit(_pair, OrderSide.Sell, holding.Quantity, pair.MakePrice(51000m), reduceOnly: true)
            : rig.Orders.Market(_pair, OrderSide.Sell, holding.Quantity, reduceOnly: true);

        await SubmitExit(rig, exit, demo ? null : holding.Id);
        var json = SignedOrder(rig, exit);
        Assert.Equal("cash", json.GetProperty("tdMode").GetString());
        Assert.Equal("sell", json.GetProperty("side").GetString());
        Assert.Equal("0.99", json.GetProperty("sz").GetString());
        Assert.Equal(limit ? "limit" : "market", json.GetProperty("ordType").GetString());
        if (limit)
        {
            Assert.Equal("51000", json.GetProperty("px").GetString());
            Assert.False(json.TryGetProperty("tgtCcy", out _));
        }
        else
        {
            Assert.Equal("base_ccy", json.GetProperty("tgtCcy").GetString());
        }
        Assert.True(exit.IsReduceOnly);
        Assert.True(exit.InitEvent.ReduceOnly);
        Assert.Equal(holding.Quantity, exit.Quantity);
        Assert.False(json.TryGetProperty("reduceOnly", out _));
        Assert.IsType<OrderSubmitted>(Assert.Single(rig.Sink.AllOrderEvents));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Issue4684_Already_normalized_cash_sell_keeps_its_size_and_order_terms(bool limit)
    {
        await using Rig rig = new();
        await rig.LoggedInAsync();
        CaptureOrders(rig);
        var pair = rig.Instrument(_pair);
        // Mimic a caller that caches the original intent but submits only the net sale.
        Order original = limit
            ? rig.Orders.Limit(_pair, OrderSide.Sell, pair.MakeQuantity(1m), pair.MakePrice(51000m), reduceOnly: true)
            : rig.Orders.Market(_pair, OrderSide.Sell, pair.MakeQuantity(1m), reduceOnly: true);
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(original);
        var normalized = OrderUnpacker.FromInitialized(original.InitEvent with
        {
            Quantity = pair.MakeQuantity(0.99m),
            ReduceOnly = false,
        });
        var submit = new SubmitOrder(original.ModuleHostId, _strategy, normalized, null, null, null, Guid.NewGuid(), TestTradingRuntime.Now);
        await rig.Client.SubmitOrderAsync(submit, CancellationToken.None).WaitAsync(Wait.Timeout);
        var json = SignedOrder(rig, original);
        Assert.True(original.IsReduceOnly);
        Assert.Equal(1m, original.Quantity.Value);
        Assert.Equal(0.99m, normalized.Quantity.Value);
        Assert.False(json.TryGetProperty("reduceOnly", out _));
        Assert.Equal("cash", json.GetProperty("tdMode").GetString());
        Assert.Equal("sell", json.GetProperty("side").GetString());
        Assert.Equal("0.99", json.GetProperty("sz").GetString());
        Assert.Equal(limit ? "51000" : "base_ccy", json.GetProperty(limit ? "px" : "tgtCcy").GetString());
        Assert.IsType<OrderSubmitted>(Assert.Single(rig.Sink.AllOrderEvents));
    }

    [Theory]
    [InlineData("buy", false)]
    [InlineData("quote", false)]
    [InlineData("buy", true)]
    [InlineData("quote", true)]
    [InlineData("no-position", false)]
    [InlineData("oversized", false)]
    [InlineData("wrong-account", false)]
    [InlineData("wrong-target", false)]
    public async Task Issue4684_Refuse_unsafe_cash_reductions_before_any_order_request(string reason, bool released)
    {
        await using Rig rig = new();
        await rig.LoggedInAsync();
        CaptureOrders(rig);
        var pair = rig.Instrument(_pair);
        Position? holding = reason == "no-position" ? null : OpenCashHolding(rig, reason == "wrong-account");
        var target = reason == "wrong-target" ? new PositionId("another4684") : holding?.Id;
        var order = rig.Orders.Market(_pair, reason == "buy" ? OrderSide.Buy : OrderSide.Sell,
            pair.MakeQuantity(reason == "oversized" ? 1m : 0.1m), reduceOnly: true, quoteQuantity: reason == "quote");
        if (released) { TrackedOrders.Release(order, pair.MakePrice(50000m)); }

        await SubmitExit(rig, order, target);
        Assert.Empty(rig.Server.RequestsTo(OrderPath));
        var result = Assert.Single(rig.Sink.AllOrderEvents);
        Assert.Equal(order.ClientOrderId, result.ClientOrderId);
        if (released)
        {
            order.Apply(Assert.IsType<OrderDenied>(result));
            Assert.Equal(OrderStatus.Denied, order.Status);
        }
        else
        {
            Assert.IsType<OrderRejected>(result);
        }
        Assert.True(order.IsReduceOnly);
    }

    [Theory]
    [InlineData(OrderStatus.Submitted, false, false)]
    [InlineData(OrderStatus.Accepted, false, false)]
    [InlineData(OrderStatus.Accepted, true, true)]
    [InlineData(OrderStatus.PendingCancel, true, true)]
    [InlineData(OrderStatus.PendingCancel, false, false)]
    [InlineData(OrderStatus.PendingUpdate, true, false)]
    public async Task Issue4684_Only_unreserved_owned_base_can_be_sold(OrderStatus status, bool fits, bool allowed)
    {
        await using Rig rig = new();
        await rig.LoggedInAsync();
        CaptureOrders(rig);
        Position holding = OpenCashHolding(rig);
        var pair = rig.Instrument(_pair);
        var first = rig.Orders.Limit(_pair, OrderSide.Sell, pair.MakeQuantity(0.5m), pair.MakePrice(51000m), reduceOnly: true);
        if (status == OrderStatus.Submitted)
        {
            first.Apply(new OrderSubmitted(first.ModuleHostId, first.StrategyId, _pair, first.ClientOrderId,
                rig.Client.AccountId, Guid.NewGuid(), TestTradingRuntime.Now, TestTradingRuntime.Now));
        }
        else
        {
            TrackedOrders.Accept(first, rig.Client.AccountId, "order4684");
            if (status == OrderStatus.PendingCancel)
            {
                first.Apply(new OrderPendingCancel(first.ModuleHostId, first.StrategyId, _pair, first.ClientOrderId,
                    first.VenueOrderId, rig.Client.AccountId, Guid.NewGuid(), TestTradingRuntime.Now, TestTradingRuntime.Now));
            }
            if (status == OrderStatus.PendingUpdate)
            {
                first.Apply(new OrderPendingUpdate(first.ModuleHostId, first.StrategyId, _pair, first.ClientOrderId,
                    first.VenueOrderId, rig.Client.AccountId, Guid.NewGuid(), TestTradingRuntime.Now, TestTradingRuntime.Now));
            }
        }
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(first, holding.Id);

        var next = rig.Orders.Market(_pair, OrderSide.Sell, pair.MakeQuantity(fits ? 0.49m : 0.5m), reduceOnly: true);
        await SubmitExit(rig, next, holding.Id);
        if (allowed)
        {
            var json = SignedOrder(rig, next);
            Assert.Equal("0.49", json.GetProperty("sz").GetString());
            Assert.False(json.TryGetProperty("reduceOnly", out _));
            Assert.IsType<OrderSubmitted>(Assert.Single(rig.Sink.AllOrderEvents));
        }
        else
        {
            Assert.Empty(rig.Server.RequestsTo(OrderPath));
            Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Issue4684_A_cash_exit_cannot_be_resized_past_the_position(bool oversize)
    {
        await using Rig rig = new();
        await rig.LoggedInAsync();
        var holding = OpenCashHolding(rig);
        var pair = rig.Instrument(_pair);
        var exit = rig.Orders.Limit(_pair, OrderSide.Sell, pair.MakeQuantity(0.5m), pair.MakePrice(51000m), reduceOnly: true);
        TrackedOrders.Accept(exit, rig.Client.AccountId, "order4684");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(exit, holding.Id);
        rig.Routes.On("POST", OkxVenue.AmendOrderPath, r => StubResponse.Json(OkxPayloads.Amended(exit.ClientOrderId.Value)));

        await rig.Client.ModifyOrderAsync(new ModifyOrder(exit.ModuleHostId, _strategy, _pair, exit.ClientOrderId,
            exit.VenueOrderId, pair.MakeQuantity(oversize ? 1m : 0.99m), null, null, null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None).WaitAsync(Wait.Timeout);
        var amendments = rig.Server.RequestsTo(OkxVenue.AmendOrderPath);
        if (oversize)
        {
            Assert.Empty(amendments);
            Assert.IsType<OrderModifyRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        }
        else
        {
            var json = Body(Assert.Single(amendments));
            Assert.False(json.TryGetProperty("reduceOnly", out _));
            Assert.Equal("0.99", json.GetProperty("newSz").GetString());
            Assert.IsType<OrderPendingUpdate>(Assert.Single(rig.Sink.AllOrderEvents));
        }
    }

    [Theory]
    [InlineData(OkxInstrumentType.Swap, false, OkxMarginMode.Cross)]
    [InlineData(OkxInstrumentType.Swap, true, OkxMarginMode.Isolated)]
    [InlineData(OkxInstrumentType.Futures, false, OkxMarginMode.Isolated)]
    [InlineData(OkxInstrumentType.Futures, true, OkxMarginMode.Cross)]
    public async Task Issue4684_Derivative_exit_still_signs_reduce_only_in_contracts(OkxInstrumentType type, bool limit, OkxMarginMode margin)
    {
        await using Rig rig = new(type, margin: margin);
        await rig.LoggedInAsync();
        CaptureOrders(rig);
        var market = type == OkxInstrumentType.Swap ? _perpetual : OkxVenue.ToMarketKey("BTC-USD_UM-261030");
        var instrument = rig.Instrument(market);
        var quantity = instrument.MakeQuantity(0.03m);
        Order exit = limit
            ? rig.Orders.Limit(market, OrderSide.Sell, quantity, instrument.MakePrice(51000m), reduceOnly: true)
            : rig.Orders.Market(market, OrderSide.Sell, quantity, reduceOnly: true);
        await rig.SubmitAsync(exit);

        var json = SignedOrder(rig, exit);
        Assert.Equal(margin == OkxMarginMode.Cross ? "cross" : "isolated", json.GetProperty("tdMode").GetString());
        Assert.Equal("3", json.GetProperty("sz").GetString());
        Assert.True(json.GetProperty("reduceOnly").GetBoolean());
        Assert.False(json.TryGetProperty("tgtCcy", out _));
        Assert.Equal(limit ? "limit" : "market", json.GetProperty("ordType").GetString());
        Assert.True(exit.IsReduceOnly);
        Assert.IsType<OrderSubmitted>(Assert.Single(rig.Sink.AllOrderEvents));
    }
}
