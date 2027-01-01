using System.Text.Json;
using Bytex.Adapters.Binance;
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
using Bytex.Core.Model.Data;
using Bytex.Core.Adapters;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Binance;

public sealed partial class BinanceRecordedTests
{
    [Fact]
    public async Task Issue3404_BatchTwo_Signature_uses_dispatch_clock_after_queue_delay()
    {
        using var http = new BinanceHttp(new BinanceDataClientConfig
        {
            AccountType = Spot, ApiKey = "fixture", ApiSecret = "fixture", BaseUrlHttp = OfflineVenue.Origin,
        }, recvWindowMs: 30);
        var wrapper = OfflineVenue.Read<HttpClientWrapper>(http, "_http");
        var gate = OfflineVenue.Read<SemaphoreSlim>(OfflineVenue.Read<RateLimiter>(wrapper, "_limiter"), "_gate");
        string? signed = null;
        OfflineVenue.Attach(wrapper).Reply = req => { signed = req.RequestUri!.Query[1..]; return "{}"; };
        await gate.WaitAsync();
        Task<JsonDocument> request;
        long released;
        try
        {
            request = http.GetSignedAsync("/api/v3/account");
            // Move the venue clock past the signing window while dispatch is blocked.
            var clock = OfflineVenue.Read<VenueClock>(http, "_clock");
            await clock.MeasureAsync(_ => Task.FromResult(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60_000L), default);
            Assert.Null(signed);
            released = clock.NowMs();
        }
        finally { gate.Release(); }

        using var response = await request;
        var parts = signed!.Split("&signature=");
        var timestamp = parts[0].Split('&').Single(s => s.StartsWith("timestamp=", StringComparison.Ordinal));
        Assert.True(long.Parse(timestamp[10..], System.Globalization.CultureInfo.InvariantCulture) >= released);
        Assert.Equal(HmacSigner.Sha256Hex("fixture", parts[0]), parts[1]);
    }

    [Fact]
    public async Task Issue3421_BatchTwo_New_instrument_published_once_before_response()
    {
        using Fixture f = new(Usd);
        f.Reply = _ => BinancePayloads.FuturesExchangeInfo.Replace("BTCUSDT", "LTCUSDT", StringComparison.Ordinal);
        var key = BinanceVenue.ToMarketKey("LTCUSDT", Usd);
        Assert.Null(f.Feed.Instruments.Find(key));
        await f.Feed.RequestAsync(new RequestInstrument(key, null, Guid.NewGuid(), _now), default);
        var result = Assert.IsType<InstrumentData>(Assert.Single((await f.Data.NextResponseAsync()).Data));
        Assert.Equal(key, result.Instrument.Id);
        Assert.Same(result.Instrument, f.Feed.Instruments.Find(key));
        Assert.Same(result.Instrument, Assert.Single(f.Data.Instruments));
    }

    [Fact]
    public async Task Issue4561_BatchTwo_Date_lower_bound_is_inclusive_at_exact_settlement()
    {
        using Fixture f = new(Usd);
        f.Reply = _ => FundingRows(100, 2);
        var at = DateTimeOffset.FromUnixTimeMilliseconds(100);
        Assert.Equal(2, (await BinanceHistory.FetchFundingRatesAsync(f.Http, f.Key, at)).Count);
        var rate = Assert.Single(await BinanceHistory.FetchFundingRatesAsync(f.Http, f.Key, at.AddTicks(1000)));
        Assert.Equal(101, rate.EventTime.ToMilliseconds());
    }

    [Fact]
    public async Task Issue4784_BatchTwo_Foreign_symbol_cannot_consume_the_requested_settlement()
    {
        using Fixture f = new(Usd);
        f.Reply = _ => """[{"symbol":"ETHUSDT","fundingTime":7,"fundingRate":"0.4"},{"symbol":"BTCUSDT","fundingTime":7,"fundingRate":"0.001"}]""";
        Assert.Equal(.001m, Assert.Single(await f.Funding(1, null)).Rate);
    }

    [Fact]
    public async Task Issue5081_BatchTwo_Only_positive_two_sided_quotes_survive()
    {
        using Fixture f = new();
        foreach (var bad in new[] { "b", "B", "a", "A", "" })
        {
            var data = new Dictionary<string, string> { ["s"] = "BTCUSDT", ["b"] = "100", ["B"] = "1", ["a"] = "101", ["A"] = "2" };
            if (bad != "") { data[bad] = "0"; }
            await f.Market(JsonSerializer.Serialize(new { stream = "btcusdt@bookTicker", data }));
        }
        var quote = Assert.IsType<QuoteTick>(Assert.Single(f.Data.TakeData()));
        Assert.Equal((100m, 1m, 101m, 2m), (quote.Bid.Value, quote.BidSize.Value, quote.Ask.Value, quote.AskSize.Value));
    }

    [Fact]
    public async Task Issue5091_BatchTwo_Reference_price_fields_are_independent()
    {
        using Fixture f = new(Usd);
        foreach (var (p, i) in new[] { ("0", "0"), ("", "101"), ("102", ""), ("103", "104") })
        {
            await f.Market(JsonSerializer.Serialize(new { stream = "btcusdt@markPrice", data = new { s = "BTCUSDT", p, i, E = 1 } }));
        }
        var messages = f.Data.TakeData();
        Assert.Equal(new[] { 102m, 103m }, messages.OfType<MarkPriceUpdate>().Select(t => t.Value.Value));
        Assert.Equal(new[] { 101m, 104m }, messages.OfType<IndexPriceUpdate>().Select(t => t.Value.Value));
    }

    [Fact]
    public async Task Issue5236_BatchTwo_Zero_quantity_snapshot_rows_are_absent()
    {
        using Fixture f = new();
        f.Reply = _ => """{"lastUpdateId":31,"bids":[["99","0"],["98","2"]],"asks":[["100","3"],["101","0"]]}""";
        await f.Feed.SubscribeAsync(Commands.Book(f.Key), default);
        var snapshot = Assert.IsType<OrderBookDeltas>(Assert.Single(f.Data.TakeData()));
        Assert.Equal(new[] { 2m, 3m }, snapshot.Deltas.Where(d => d.Action == BookAction.Add).Select(d => d.Order.Size.Value));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue5262_BatchTwo_Trades_require_price_and_size(bool stream)
    {
        using Fixture f = new();
        var rows = new[] { ("0", "2"), ("100", "0"), ("101", "3") }
            .Select((r, n) => new Dictionary<string, object> { ["s"] = "BTCUSDT", ["t"] = 10 + n, ["a"] = 10 + n, ["p"] = r.Item1, ["q"] = r.Item2, ["T"] = 2, ["m"] = false }).ToList();
        if (stream)
        {
            foreach (var data in rows) { await f.Market(JsonSerializer.Serialize(new { stream = "btcusdt@trade", data })); }
        }
        else
        {
            f.Reply = _ => JsonSerializer.Serialize(rows);
            await f.Feed.RequestAsync(Commands.RequestTrades(f.Key, null, null, null), default);
        }
        var trade = Assert.IsType<TradeTick>(Assert.Single(stream ? f.Data.TakeData() : (await f.Data.NextResponseAsync()).Data));
        Assert.Equal(("12", 101m, 3m), (trade.TradeId.Value, trade.Price.Value, trade.Size.Value));
    }

    [Theory]
    [InlineData(Spot, 100, 5)]
    [InlineData(Spot, 500, 25)]
    [InlineData(Spot, 1000, 50)]
    [InlineData(Usd, 20, 2)]
    [InlineData(Usd, 501, 20)]
    [InlineData(Coin, 101, 10)]
    public async Task Issue5357_BatchTwo_Budget_is_debited_at_requested_depth(BinanceAccountType type, int depth, int cost)
    {
        using Fixture f = new(type);
        var wrapper = OfflineVenue.Read<HttpClientWrapper>(f.Http, "_http");
        var budget = OfflineVenue.Read<RateLimiter>(wrapper, "_limiter");
        var entries = OfflineVenue.Read<Queue<DateTime>>(budget, "_timestamps");
        f.Reply = _ => BinancePayloads.DepthSnapshot;
        await f.Feed.SubscribeAsync(Commands.Book(f.Key, depth), default);
        Assert.Single(f.Calls);
        Assert.Equal(cost, entries.Count);
        using var timer = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            budget.WaitAsync(BinanceVenue.RequestWeightPerMinute - cost + 1, timer.Token));
        Assert.Equal(cost, entries.Count);
    }

    [Theory]
    [InlineData(Spot)]
    [InlineData(Usd)]
    public async Task Issue4517_BatchTwo_Empty_change_does_not_replace(BinanceAccountType type)
    {
        using Fixture f = new(type);
        var order = f.Add();
        await f.Client.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, _strategy, f.Key, order.ClientOrderId,
            order.VenueOrderId, null, null, null, null, Guid.NewGuid(), _now), default);
        Assert.Empty(f.Calls);
        Assert.IsType<OrderModifyRejected>(Assert.Single(f.Sink.AllOrderEvents));
        Assert.Equal(OrderStatus.Accepted, order.Status);
    }

    [Fact]
    public async Task Issue4116_BatchTwo_Limit_does_not_accept_trigger_update()
    {
        using Fixture f = new();
        var order = f.Add();
        await f.Client.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, _strategy, f.Key, order.ClientOrderId,
            order.VenueOrderId, null, null, f.Instrument.MakePrice(95), null, Guid.NewGuid(), _now), default);
        Assert.Empty(f.Calls);
        Assert.IsType<OrderModifyRejected>(Assert.Single(f.Sink.AllOrderEvents));
    }

    [Fact]
    public Task Issue3696_BatchTwo_Cancel_after_timeout_and_reconciliation() => RecoverAttempt(true);

    [Fact]
    public Task Issue3754_BatchTwo_Modify_after_timeout_and_reconciliation() => RecoverAttempt(false);

    private static async Task RecoverAttempt(bool cancel)
    {
        using Fixture f = new();
        var order = f.Add();
        Task Attempt() => cancel ? f.Client.CancelOrderAsync(new CancelOrder(order.ModuleHostId, _strategy, f.Key,
            order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), _now), default) : f.Amend(order);
        f.Reply = _ => throw new TaskCanceledException("synthetic transport timeout");
        try { await Attempt(); }
        catch (OperationCanceledException) { }
        foreach (var e in f.Sink.AllOrderEvents) { order.Apply(e); }
        var actual = await Report(f, "LIMIT");
        Assert.Equal(OrderStatus.Accepted, actual.OrderStatus);
        Assert.Equal(actual.OrderStatus, order.Status);
        Assert.Equal(actual.Price, order.Price);
        Assert.Equal(actual.Quantity, order.Quantity);
        Assert.DoesNotContain(f.Sink.AllOrderEvents, e => e is OrderCanceled or OrderUpdated);
        int callsBeforeRetry = f.Calls.Count;
        f.Reply = _ => cancel ? "{}" : """{"newOrderResult":"SUCCESS","newOrderResponse":{"orderId":29}}""";
        await Attempt();
        Assert.Equal(callsBeforeRetry + 1, f.Calls.Count);
        if (cancel) { Assert.IsType<OrderPendingCancel>(f.Sink.AllOrderEvents.Last()); }
        else { Assert.IsType<OrderUpdated>(f.Sink.AllOrderEvents.Last()); }
    }

    [Fact]
    public async Task Issue3810_BatchTwo_Order_history_applies_exact_boundaries()
    {
        using Fixture f = new();
        f.Reply = _ => JsonSerializer.Serialize(Enumerable.Range(10, 4).Select(time => new
        {
            symbol = "BTCUSDT", orderId = time, side = "BUY", status = "NEW", type = "LIMIT", time,
            origQty = "1", executedQty = "0", price = "100", timeInForce = "GTC",
        }));
        var end = UnixNanos.FromMilliseconds(12);
        var from = UnixNanos.FromMilliseconds(10);
        var exact = await f.Client.GenerateOrderStatusReportsAsync(f.Key, from, end, false, default);
        Assert.Equal(new long[] { 10, 11, 12 }, exact.Select(r => r.TsAccepted.ToMilliseconds()));
        var inside = await f.Client.GenerateOrderStatusReportsAsync(f.Key, from.AddNanos(1), end, false, default);
        Assert.Equal(new long[] { 11, 12 }, inside.Select(r => r.TsAccepted.ToMilliseconds()));
    }

    [Fact]
    public async Task Issue4043_BatchTwo_Explicit_zero_resets_restored_balance()
    {
        using Fixture f = new();
        var publish = OfflineVenue.Delegate<Func<CancellationToken, Task>>(f.Client, "PublishAccountStateAsync");
        Dictionary<string, decimal> restored = new();
        foreach (var value in new[] { "5", "0" })
        {
            f.Reply = _ => $$"""{"balances":[{"asset":"BTC","free":"{{value}}","locked":"0"},{"asset":"USDT","free":"1","locked":"0"}]}""";
            await publish(default);
            foreach (var b in (await f.Sink.NextAccountStateAsync()).Balances) { restored[b.Currency.Code] = b.Total.Amount; }
            Assert.Equal(value == "5" ? 5m : 0m, restored["BTC"]);
        }
    }

    private const string Partial = """
        {"e":"executionReport","c":"tracked","S":"BUY","o":"LIMIT","x":"TRADE","X":"PARTIALLY_FILLED","i":28,"l":"3","L":"100","t":41,"m":false,"E":100}
        """;

    [Fact]
    public async Task Issue4299_BatchTwo_Duplicate_fills_and_terminal_frames_are_ignored()
    {
        using Fixture f = new();
        f.Add();
        await Admit(f);
        await f.Account(Partial);
        await f.Account(Partial);
        await f.Account(Event("CANCELED", 28));
        await f.Account(Event("CANCELED", 28));
        Assert.Collection(f.Sink.AllOrderEvents,
            e => Assert.IsType<OrderFilled>(e), e => Assert.IsType<OrderCanceled>(e));
    }

    [Fact]
    public async Task Issue4299_BatchTwo_Trigger_is_not_rolled_back_by_new()
    {
        using Fixture f = new();
        var order = f.Add();
        order.Apply(new OrderTriggered(order.ModuleHostId, _strategy, f.Key, order.ClientOrderId, order.VenueOrderId,
            order.AccountId, Guid.NewGuid(), _now, _now));
        await Admit(f);
        await f.Account(Event("NEW", 28));
        Assert.Empty(f.Sink.AllOrderEvents);
        Assert.Equal(OrderStatus.Triggered, order.Status);
    }

    [Fact]
    public async Task Issue3664_BatchTwo_Replacement_restores_prior_fills_once()
    {
        using Fixture f = new();
        var order = f.Orders.Limit(f.Key, OrderSide.Buy, f.Instrument.MakeQuantity(10), f.Instrument.MakePrice(100),
            clientOrderId: new ClientOrderId("tracked"));
        TrackedOrders.Accept(order, f.Client.AccountId, "28");
        f.Runtime.TradingRuntime.Cache.AddOrder(order);
        await Admit(f);
        await f.Account(Partial);
        order.Apply(await f.Sink.NextOrderEventAsync<OrderFilled>());
        f.Reply = _ => """{"newOrderResult":"SUCCESS","newOrderResponse":{"orderId":29}}""";
        await f.Amend(order);
        Assert.Contains("quantity=7", Assert.Single(f.Calls).Query);
        order.Apply(await f.Sink.NextOrderEventAsync<OrderPendingUpdate>());
        order.Apply(await f.Sink.NextOrderEventAsync<OrderUpdated>());
        f.Reply = _ => """
            {"symbol":"BTCUSDT","orderId":29,"clientOrderId":"tracked","side":"BUY","type":"LIMIT","status":"PARTIALLY_FILLED","price":"99","origQty":"7","executedQty":"2","avgPrice":"99","timeInForce":"GTC"}
            """;
        var report = await f.Client.GenerateOrderStatusReportAsync(f.Key, order.ClientOrderId, order.VenueOrderId, default);
        Assert.NotNull(report);
        Assert.Equal((10m, 5m, 5m), (report.Quantity.Value, report.FilledQuantity.Value, report.Quantity.Value - report.FilledQuantity.Value));

        // A fresh leg is still part of the partially filled logical order.
        f.Reply = _ => """
            {"symbol":"BTCUSDT","orderId":29,"clientOrderId":"tracked","side":"BUY","type":"LIMIT","status":"NEW","price":"99","origQty":"7","executedQty":"0","timeInForce":"GTC"}
            """;
        var waiting = await f.Client.GenerateOrderStatusReportAsync(f.Key, order.ClientOrderId, order.VenueOrderId, default);
        Assert.NotNull(waiting);
        Assert.Equal(OrderStatus.PartiallyFilled, waiting.OrderStatus);
        Assert.Equal(3m, waiting.FilledQuantity.Value);
        await f.Account(Partial.Replace("\"t\":41", "\"t\":42", StringComparison.Ordinal)
            .Replace("\"l\":\"3\"", "\"l\":\"1\"", StringComparison.Ordinal));
        order.Apply(await f.Sink.NextOrderEventAsync<OrderFilled>());
        var late = await f.Client.GenerateOrderStatusReportAsync(f.Key, order.ClientOrderId, order.VenueOrderId, default);
        Assert.NotNull(late);
        Assert.Equal((11m, 4m), (late.Quantity.Value, late.FilledQuantity.Value));
    }

    [Fact]
    public async Task An_in_place_amend_of_a_replacement_leg_keeps_what_earlier_legs_filled()
    {
        using Fixture f = new();
        var order = f.Orders.Limit(f.Key, OrderSide.Buy, f.Instrument.MakeQuantity(10), f.Instrument.MakePrice(100),
            clientOrderId: new ClientOrderId("tracked"));
        TrackedOrders.Accept(order, f.Client.AccountId, "28");
        f.Runtime.TradingRuntime.Cache.AddOrder(order);
        await Admit(f);
        await f.Account(Partial);
        order.Apply(await f.Sink.NextOrderEventAsync<OrderFilled>());
        f.Reply = _ => """{"newOrderResult":"SUCCESS","newOrderResponse":{"orderId":29}}""";
        await f.Amend(order);
        order.Apply(await f.Sink.NextOrderEventAsync<OrderPendingUpdate>());
        order.Apply(await f.Sink.NextOrderEventAsync<OrderUpdated>());
        f.Runtime.TradingRuntime.Cache.UpdateOrder(order);

        // Somebody else reduces the new leg from 7 to 5; 3 were filled before it.
        await f.Account("""{"e":"executionReport","c":"by-hand","C":"tracked","x":"REPLACED","X":"NEW","i":29,"q":"5","p":"99","E":1300}""");

        OrderUpdated updated = await f.Sink.NextOrderEventAsync<OrderUpdated>();
        Assert.Equal(8m, updated.Quantity.Value);
        order.Apply(updated);

        f.Reply = _ => """
            {"symbol":"BTCUSDT","orderId":29,"clientOrderId":"by-hand","side":"BUY","type":"LIMIT","status":"NEW","price":"99","origQty":"5","executedQty":"0","timeInForce":"GTC"}
            """;
        var report = await f.Client.GenerateOrderStatusReportAsync(f.Key, null, order.VenueOrderId, default);
        Assert.NotNull(report);
        Assert.Equal((8m, 3m), (report.Quantity.Value, report.FilledQuantity.Value));
    }

    [Fact]
    public async Task Issue3754_BatchTwo_Explicit_cancel_before_failed_replace_is_not_lost()
    {
        using Fixture f = new();
        var order = f.Add();
        await Admit(f);
        f.Reply = _ =>
        {
            f.Account(Event("CANCELED", 28)).GetAwaiter().GetResult();
            throw new TaskCanceledException("Synthetic timed-out response");
        };
        await f.Amend(order);
        await f.Account(Event("CANCELED", 28));
        Assert.Collection(f.Sink.AllOrderEvents,
            e => Assert.IsType<OrderPendingUpdate>(e),
            e => Assert.IsType<OrderModifyRejected>(e),
            e => Assert.IsType<OrderCanceled>(e));
        foreach (var e in f.Sink.AllOrderEvents) { order.Apply(e); }
        Assert.Equal(OrderStatus.Canceled, order.Status);
    }

    [Fact]
    public async Task Issue5797_BatchTwo_Terminated_quote_buy_has_base_quantity()
    {
        using Fixture f = new();
        f.Reply = _ => """
            {"symbol":"BTCUSDT","orderId":28,"clientOrderId":"tracked","side":"BUY","type":"MARKET","status":"FILLED","origQty":"0","executedQty":"0.4","cummulativeQuoteQty":"40","timeInForce":"GTC"}
            """;
        var report = await f.Client.GenerateOrderStatusReportAsync(f.Key, null, new VenueOrderId("28"), default);
        Assert.NotNull(report);
        Assert.Equal((.4m, .4m), (report.Quantity.Value, report.FilledQuantity.Value));
    }

    [Fact]
    public async Task Issue4695_BatchTwo_Disconnect_wins_over_overlapping_expiry_frames()
    {
        await using BinanceExecRig rig = new(Usd);
        await rig.ConnectAsync("""[{"asset":"USDT","balance":"100","availableBalance":"90"}]""", "first", "next");
        Assert.Equal("connected", await rig.Sink.NextConnectionEventAsync());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        string path = BinanceVenue.ListenKeyPath(Usd);
        rig.Routes.On("DELETE", path, _ =>
        {
            entered.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(10));
            return StubResponse.Json("{}");
        });
        var feed = OfflineVenue.Delegate<Func<string, Task>>(rig.Client, "HandleUserMessageAsync");
        const string expiry = """{"e":"listenKeyExpired","listenKey":"first"}""";
        await feed(expiry);
        await entered.Task.WaitAsync(Wait.Timeout);
        await feed(expiry);
        var stopping = rig.Client.DisconnectAsync(default);
        release.Set();
        await stopping.WaitAsync(Wait.Timeout);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => rig.Server.NextSessionAsync(TimeSpan.FromMilliseconds(500)));
        Assert.Single(rig.Server.RequestsTo(path), r => r.Method == "POST");
        Assert.False(rig.Client.IsConnected);
    }
}
