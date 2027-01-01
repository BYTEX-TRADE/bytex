using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Bybit;

public sealed partial class BybitExecutionClientTests
{
    [Fact]
    public async Task Issue4082_Cancel_all_targets_only_orders_of_the_requesting_strategy()
    {
        await using BybitExecRig rig = new(BybitProductType.Spot);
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

        var requests = rig.Server.Requests.Skip(before).Where(r => r.Method == "POST").ToArray();
        Assert.Equal(2, requests.Length);
        string transmitted = string.Join(" ", requests.Select(r => r.Path + r.Body + r.RawQuery));
        Assert.Contains("FirstOrderStop", transmitted, StringComparison.Ordinal);
        Assert.Contains("StopOrder", transmitted, StringComparison.Ordinal);
        Assert.True(transmitted.Contains("FirstOrder", StringComparison.Ordinal) || transmitted.Contains("101", StringComparison.Ordinal));
        Assert.DoesNotContain("OtherOrder", transmitted, StringComparison.Ordinal);
        Assert.DoesNotContain("202", transmitted, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue3402_Uncertain_placement_is_sent_once_and_reconciled_when_visible(bool visible)
    {
        await using BybitExecRig rig = new(BybitProductType.Linear);
        rig.Routes.On("POST", "/v5/order/create", _ => StubResponse.Error(503, "{}"));
        var order = Build(rig, "limit-gtc");
        var listing = new { symbol = "BTCUSDT", orderLinkId = order.ClientOrderId.Value, orderId = "417",
            side = "Buy", orderType = "Limit", timeInForce = "GTC", orderStatus = "New", qty = "0.5",
            cumExecQty = "0", price = "25000.1", createdTime = "1700000000000", updatedTime = "1700000000000" };
        rig.Routes.On("GET", "/v5/order/realtime", BybitPayloads.Envelope(JsonSerializer.Serialize(new { list = visible ? new[] { listing } : [] })))
            .On("GET", "/v5/order/history", BybitPayloads.Envelope("""{"list":[]}"""))
            .On("GET", "/v5/execution/list", BybitPayloads.Envelope("""{"list":[]}"""));
        await rig.SubmitAsync(order);

        Assert.Single(rig.Server.RequestsTo("/v5/order/create"));
        Assert.Equal(order.ClientOrderId.Value, Assert.Single(rig.Server.RequestsTo("/v5/order/realtime")).Query("orderLinkId"));
        if (visible)
        {
            Assert.Equal(OrderStatus.Accepted, order.Status);
            Assert.Equal(new VenueOrderId("417"), order.VenueOrderId);
        }
        else
        {
            Assert.Single(rig.Server.RequestsTo("/v5/order/history"));
            Assert.IsType<OrderSubmitted>(Assert.Single(rig.Sink.AllOrderEvents));
        }
        Assert.DoesNotContain(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }

    private const string SetLeveragePath = "/v5/position/set-leverage";

    private const string EmptyWallet = """{"list":[{"accountType":"UNIFIED","coin":[]}]}""";

    [Fact]
    public async Task Leverage_changes_stay_inside_the_ten_a_second_the_venue_accepts()
    {
        await using BybitExecRig rig = new(BybitProductType.Linear, leverage: 2m);
        AddCachedPerpetuals(rig, 24);
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        Queue<TimeSpan> recent = new();
        int refused = 0;
        rig.Routes.On("POST", SetLeveragePath, _ =>
        {
            lock (recent)
            {
                // The stand-in forgets a call a tenth of a second early, so that delivery jitter cannot fail the test.
                while (recent.TryPeek(out TimeSpan oldest) && clock.Elapsed - oldest >= TimeSpan.FromSeconds(0.9))
                {
                    recent.Dequeue();
                }

                if (recent.Count >= 10)
                {
                    refused++;
                    return StubResponse.Json("""{"retCode":10006,"retMsg":"Too many visits!","result":{}}""");
                }

                recent.Enqueue(clock.Elapsed);
                return StubResponse.Json(BybitPayloads.Envelope("{}"));
            }
        });

        await rig.ConnectAsync(EmptyWallet);

        Assert.True(rig.Server.RequestsTo(SetLeveragePath).Count() > 20);
        Assert.Equal(0, refused);
    }

    [Fact]
    public async Task Leverage_for_more_than_two_hundred_contracts_is_refused_before_any_is_sent()
    {
        await using BybitExecRig rig = new(BybitProductType.Linear, leverage: 2m);
        AddCachedPerpetuals(rig, 201);

        InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => rig.Client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout));

        Assert.Contains("instrumentProvider.loadIds", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Server.RequestsTo(SetLeveragePath));
    }

    [Fact]
    public async Task Contracts_named_in_load_ids_are_set_when_more_than_two_hundred_are_loaded()
    {
        await using BybitExecRig rig = new(BybitProductType.Linear, leverage: 2m,
            provider: new Core.Adapters.InstrumentProviderConfig { LoadIds = [BybitExecRig.Perpetual().Id] });
        AddCachedPerpetuals(rig, 201);
        rig.Routes.On("POST", SetLeveragePath, BybitPayloads.Envelope("{}"));

        await rig.ConnectAsync(EmptyWallet);

        RecordedRequest sent = Assert.Single(rig.Server.RequestsTo(SetLeveragePath));
        Assert.Contains("\"BTCUSDT\"", sent.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Load_ids_that_name_none_of_too_many_contracts_refuse_the_start()
    {
        await using BybitExecRig rig = new(BybitProductType.Linear, leverage: 2m,
            provider: new Core.Adapters.InstrumentProviderConfig { LoadIds = [MarketKey.Parse("bx-market:v2/BYBIT/NOSUCHUSDT-PERP")] });
        AddCachedPerpetuals(rig, 201);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => rig.Client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout));

        Assert.Empty(rig.Server.RequestsTo(SetLeveragePath));
    }

    private static void AddCachedPerpetuals(BybitExecRig rig, int count)
    {
        for (int i = 0; i < count; i++)
        {
            string symbol = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"A{i}USDT");
            rig.TradingRuntime.TradingRuntime.Cache.AddInstrument(new Bytex.Core.Model.Instruments.CryptoPerpetual(new Bytex.Core.Model.Instruments.InstrumentSpec
            {
                Id = MarketKey.Parse($"bx-market:v2/BYBIT/{symbol}-PERP"), RawSymbol = new Symbol(symbol),
                AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
                QuoteCurrency = Currencies.USDT, BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.USDT,
                PricePrecision = 1, SizePrecision = 3, PriceIncrement = new Price(0.1m, 1),
                SizeIncrement = new Quantity(0.001m, 3), MaxLeverage = 100m,
            }));
        }
    }
}
