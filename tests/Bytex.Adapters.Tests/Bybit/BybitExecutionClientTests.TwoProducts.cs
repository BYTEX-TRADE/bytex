using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Bybit;

// Why: one node may run a client per product on one venue, and the risk checks read the account of the client an
// order goes to. The spot client holds a cash account and the linear client a margin account, so the two cannot
// share an id: the first to report decides which kind both get.
public sealed class BybitTwoProductAccountTests
{
    private static BybitExecutionClient Client(BybitProductType type, LoopbackServer server, TestTradingRuntime runtime) =>
        new(new ClientId($"BYBIT-{type}"), new BybitExecutionClientConfig
        {
            ProductType = type,
            ApiKey = BybitExecRig.ApiKey,
            ApiSecret = BybitExecRig.ApiSecret,
            BaseUrlHttp = server.HttpBase,
            BaseUrlWs = server.WsBase,
            InstrumentProvider = new InstrumentProviderConfig { LoadAll = true },
        }, runtime.Services);

    private static LoopbackServer Server(string instruments) => new(new Routes()
        .On("GET", "/v5/market/instruments-info", instruments)
        .On("GET", "/v5/account/wallet-balance", BybitPayloads.Envelope("""
            {"list":[{"accountType":"UNIFIED","coin":[
              {"coin":"USDT","walletBalance":"10000","locked":"0","totalOrderIM":"0","totalPositionIM":"0"}]}]}
            """))
        .On("POST", "/v5/order/create", BybitPayloads.Envelope("""{"orderId":"1","orderLinkId":"x"}"""))
        .Handle);

    [Fact]
    public async Task A_linear_short_is_checked_against_margin_when_the_spot_client_connects_first()
    {
        await using Node node = new();
        await node.ConnectAsync(node.Spot, node.Linear);

        LimitOrder order = node.Sell(BybitExecRig.Perpetual().Id, node.Linear);

        Assert.Empty(order.Events.OfType<OrderDenied>().Select(d => d.Reason));
        using CancellationTokenSource limit = new(Wait.Timeout);
        while (node.LinearServer.RequestsTo("/v5/order/create").Count == 0)
        {
            await Task.Delay(20, limit.Token);
        }
    }

    [Fact]
    public async Task A_spot_sale_of_a_coin_not_held_is_denied_when_the_linear_client_connects_first()
    {
        await using Node node = new();
        await node.ConnectAsync(node.Linear, node.Spot);

        LimitOrder order = node.Sell(new MarketKey(new Symbol("BTCUSDT"), BybitVenue.Venue), node.Spot);

        OrderDenied denied = Assert.Single(order.Events.OfType<OrderDenied>());
        Assert.StartsWith("INSUFFICIENT_BALANCE", denied.Reason, StringComparison.Ordinal);
    }

    private sealed class Node : IAsyncDisposable
    {
        private readonly LoopbackServer _spotServer = Server(BybitPayloads.SpotInstruments);
        private readonly TestTradingRuntime _runtime = new();

        public Node()
        {
            LinearServer = Server(BybitPayloads.LinearInstrumentsPage1.Replace("cursor-page-2", string.Empty, StringComparison.Ordinal));
            Spot = Client(BybitProductType.Spot, _spotServer, _runtime);
            Linear = Client(BybitProductType.Linear, LinearServer, _runtime);
            _runtime.TradingRuntime.AddExecutionClient(Spot);
            _runtime.TradingRuntime.AddExecutionClient(Linear);
            _runtime.TradingRuntime.Start();
        }

        public LoopbackServer LinearServer { get; }

        public BybitExecutionClient Spot { get; }

        public BybitExecutionClient Linear { get; }

        public async Task ConnectAsync(BybitExecutionClient first, BybitExecutionClient second)
        {
            await first.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
            await second.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
        }

        public LimitOrder Sell(MarketKey market, BybitExecutionClient through)
        {
            Instrument instrument = _runtime.TradingRuntime.Cache.Instrument(market)!;
            OrderFactory orders = new(_runtime.Services.ModuleHostId, BybitExecRig.Strategy, _runtime.Clock);
            LimitOrder order = orders.Limit(market, OrderSide.Sell, instrument.MakeQuantity(0.01m), instrument.MakePrice(50_000m));
            _runtime.TradingRuntime.Cache.AddOrder(order, null);
            _runtime.TradingRuntime.MessageBus.Send(Endpoints.OrderPolicyExecute, new SubmitOrder(order.ModuleHostId, order.StrategyId, order,
                null, null, through.ClientId, Guid.NewGuid(), _runtime.Clock.Timestamp));
            return order;
        }

        public async ValueTask DisposeAsync()
        {
            await Spot.DisconnectAsync(CancellationToken.None);
            await Linear.DisconnectAsync(CancellationToken.None);
            _runtime.Dispose();
            await _spotServer.DisposeAsync();
            await LinearServer.DisposeAsync();
        }
    }
}
