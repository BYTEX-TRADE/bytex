using Bytex.Adapters.Gate;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Gate;

public sealed class GateFuturesTifTests
{
    private sealed class FuturesRig : IAsyncDisposable
    {
        public FuturesRig()
        {
            Routes routes = new Routes()
                .On("GET", "/api/v4/futures/usdt/contracts", GatePayloads.FuturesContracts)
                .On("GET", "/api/v4/futures/usdt/accounts", GatePayloads.FuturesAccount)
                .On("GET", "/api/v4/futures/usdt/positions", GatePayloads.FuturesPositions)
                .On("POST", "/api/v4/futures/usdt/orders", _ => StubResponse.Json(GatePayloads.FuturesOrder("t-O-1", 500)));
            Server = new LoopbackServer(routes.Handle);
            TradingRuntime = new TestTradingRuntime();
            Client = new GateExecutionClientFactory().Create(
                new ClientId("GATE"),
                new GateExecutionClientConfig
                {
                    ProductType = GateProductType.Futures,
                    ApiKey = "test-key",
                    ApiSecret = "test-secret",
                    BaseUrlHttp = Server.HttpBase,
                    BaseUrlWs = Server.WsBase,
                    InstrumentProvider = new InstrumentProviderConfig { LoadAll = true },
                },
                TradingRuntime.Services);
            Client.AttachSink(Sink);
            Orders = new OrderFactory(TradingRuntime.Services.ModuleHostId, new StrategyId("Probe-001"), TradingRuntime.Clock);
        }

        public LoopbackServer Server { get; }
        public TestTradingRuntime TradingRuntime { get; }
        public IExecutionClient Client { get; }
        public RecordingExecutionSink Sink { get; } = new();
        public OrderFactory Orders { get; }

        public Instrument Instrument => ((GateFuturesExecutionClient)Client).Instruments.Find(MarketKey.Parse("bx-market:v2/GATE/BTC_USDT"))!;

        public async Task<FuturesRig> InitAsync()
        {
            await Client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
            return this;
        }

        public Task SubmitAsync(Order order) =>
            Client.SubmitOrderAsync(new SubmitOrder(TradingRuntime.Services.ModuleHostId, new StrategyId("Probe-001"), order, null, null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None).WaitAsync(Wait.Timeout);

        public async ValueTask DisposeAsync()
        {
            await Client.DisconnectAsync(CancellationToken.None);
            Client.Dispose();
            TradingRuntime.Dispose();
            await Server.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(TimeInForce.Gtd)]
    [InlineData(TimeInForce.Day)]
    public async Task Futures_limit_with_unsupported_time_in_force_is_rejected_locally(TimeInForce tif)
    {
        await using FuturesRig rig = await new FuturesRig().InitAsync();
        UnixNanos? expire = tif == TimeInForce.Gtd ? UnixNanos.FromMilliseconds(1_700_003_600_000) : null;
        LimitOrder order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Instrument.MakeQuantity(0.01m), rig.Instrument.MakePrice(50_000m), tif, expire);

        await rig.SubmitAsync(order);

        OrderRejected rejected = Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Contains(tif.ToString(), rejected.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.Server.RequestsTo("/api/v4/futures/usdt/orders"));
    }

    [Theory]
    [InlineData(TimeInForce.Ioc)]
    [InlineData(TimeInForce.Fok)]
    public async Task Futures_post_only_with_non_gtc_time_in_force_is_rejected_locally(TimeInForce tif)
    {
        await using FuturesRig rig = await new FuturesRig().InitAsync();
        LimitOrder order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Instrument.MakeQuantity(0.01m), rig.Instrument.MakePrice(50_000m), tif, postOnly: true);

        await rig.SubmitAsync(order);

        OrderRejected rejected = Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Contains("PostOnly", rejected.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.Server.RequestsTo("/api/v4/futures/usdt/orders"));
    }
}
