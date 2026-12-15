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
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Okx;

public sealed class OkxSubmitTifTests
{
    private static readonly MarketKey _pair = MarketKey.Parse("bx-market:v2/OKX/BTC-USDT");
    private static readonly StrategyId _strategy = new("Probe-001");

    private sealed class SpotRig : IAsyncDisposable
    {
        public SpotRig()
        {
            Routes routes = new Routes()
                .On("GET", "/api/v5/public/instruments", OkxPayloads.SpotInstruments)
                .On("GET", "/api/v5/account/balance", OkxPayloads.AccountBalance);
            Server = new LoopbackServer(routes.Handle);
            TradingRuntime = new TestTradingRuntime();
            Client = new OkxExecutionClient(new ClientId("OKX"), new OkxExecutionClientConfig
            {
                InstrumentType = OkxInstrumentType.Spot,
                ApiKey = "test-key",
                ApiSecret = "8A4C3F2E1D0B9A8C7E6F5D4C3B2A1908",
                ApiPassphrase = "bytex-test",
                BaseUrlHttp = Server.HttpBase,
                BaseUrlWs = Server.WsBase,
                InstrumentProvider = new InstrumentProviderConfig { LoadAll = true },
            }, TradingRuntime.Services);
            Client.AttachSink(Sink);
            Orders = new OrderFactory(TradingRuntime.Services.ModuleHostId, _strategy, TradingRuntime.Clock, useHyphens: false);
        }

        public LoopbackServer Server { get; }
        public TestTradingRuntime TradingRuntime { get; }
        public OkxExecutionClient Client { get; }
        public RecordingExecutionSink Sink { get; } = new();
        public OrderFactory Orders { get; }
        public Instrument Instrument => Client.Instruments.Find(_pair)!;

        public async Task<SpotRig> InitAsync()
        {
            await Client.Instruments.LoadAllAsync(CancellationToken.None);
            return this;
        }

        public Task SubmitAsync(Order order) =>
            Client.SubmitOrderAsync(new SubmitOrder(TradingRuntime.Services.ModuleHostId, _strategy, order, null, null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None).WaitAsync(Wait.Timeout);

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
    public async Task Limit_with_unsupported_time_in_force_is_rejected_locally(TimeInForce tif)
    {
        await using SpotRig rig = await new SpotRig().InitAsync();
        UnixNanos? expire = tif == TimeInForce.Gtd ? UnixNanos.FromMilliseconds(1_700_003_600_000) : null;
        LimitOrder order = rig.Orders.Limit(_pair, OrderSide.Buy, rig.Instrument.MakeQuantity(0.01m), rig.Instrument.MakePrice(100m), tif, expire);

        await rig.SubmitAsync(order);

        OrderRejected rejected = Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Contains(tif.ToString(), rejected.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.Server.RequestsTo("/api/v5/trade/order"));
    }

    [Theory]
    [InlineData(TimeInForce.Ioc)]
    [InlineData(TimeInForce.Fok)]
    public async Task Post_only_with_non_gtc_time_in_force_is_rejected_locally(TimeInForce tif)
    {
        await using SpotRig rig = await new SpotRig().InitAsync();
        LimitOrder order = rig.Orders.Limit(_pair, OrderSide.Buy, rig.Instrument.MakeQuantity(0.01m), rig.Instrument.MakePrice(100m), tif, postOnly: true);

        await rig.SubmitAsync(order);

        OrderRejected rejected = Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Contains("PostOnly", rejected.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.Server.RequestsTo("/api/v5/trade/order"));
    }
}
