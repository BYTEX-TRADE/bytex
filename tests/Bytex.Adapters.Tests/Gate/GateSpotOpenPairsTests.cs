using Bytex.Adapters.Gate;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Gate;

// Why: a report with no instrument asks "what pairs does this node hold orders on", and the pair set used to be
// the orders the cache counts as OPEN only - so a mass status taken while an order was still in flight asked about
// nothing, and a bounded historical or fill report taken after the orders had filled and closed asked about nothing
// either. A cold start asked about nothing until the first order event arrived, even though Gate lists every pair
// with resting spot orders at an account-wide endpoint. These pin the three sources of pairs a no-instrument
// report can stand on: resting orders, in-flight orders, and the venue's own listing.
public sealed class GateSpotOpenPairsTests
{
    private const string ApiKey = "cafebabe0123456789abcdef";
    private const string ApiSecret = "0123456789abcdef0123456789abcdef";
    private static readonly StrategyId _strategy = new("Probe-001");
    private static readonly MarketKey _btc = MarketKey.Parse("bx-market:v2/GATE/BTC_USDT");
    private static readonly AccountId _account = new("SIM-001");

    private sealed class Rig : IAsyncDisposable
    {
        private Rig(LoopbackServer server, TestTradingRuntime runtime, GateExecutionClient client)
        {
            Server = server;
            Runtime = runtime;
            Client = client;
            Orders = new OrderFactory(runtime.Services.ModuleHostId, _strategy, runtime.Clock);
        }

        public LoopbackServer Server { get; }

        public TestTradingRuntime Runtime { get; }

        public GateExecutionClient Client { get; }

        public OrderFactory Orders { get; }

        public static async Task<Rig> ConnectAsync(bool stubOpenOrders = false)
        {
            Routes routes = new Routes()
                .On("GET", "/api/v4/spot/currency_pairs", GatePayloads.CurrencyPairs)
                .On("GET", "/api/v4/spot/accounts", GatePayloads.SpotAccounts)
                .On("GET", "/api/v4/spot/orders", r =>
                {
                    string status = r.Query("status") ?? "open";
                    return StubResponse.Json("[" + GatePayloads.SpotOrder(
                        "t-O-1",
                        status: status == "open" ? "open" : "closed",
                        finishAs: status == "open" ? "open" : "filled") + "]");
                })
                .On("GET", "/api/v4/spot/my_trades", _ => StubResponse.Json("""
                    [
                      {
                        "id": "9001",
                        "create_time": "1730000005",
                        "create_time_ms": "1730000005000.0",
                        "currency_pair": "BTC_USDT",
                        "side": "buy",
                        "role": "maker",
                        "amount": "0.5",
                        "price": "83500.0",
                        "order_id": "170000001",
                        "fee": "0.0835",
                        "fee_currency": "USDT",
                        "text": "t-O-1"
                      }
                    ]
                    """));
            if (stubOpenOrders)
            {
                routes.On("GET", "/api/v4/spot/open_orders", _ => StubResponse.Json("[" + GatePayloads.SpotOrder("t-O-1") + "]"));
            }

            LoopbackServer server = new(routes.Handle);
            TestTradingRuntime runtime = new();
            GateExecutionClient client = new(new ClientId("GATE"), new GateExecutionClientConfig
            {
                ProductType = GateProductType.Spot,
                ApiKey = ApiKey,
                ApiSecret = ApiSecret,
                BaseUrlHttp = server.HttpBase,
                BaseUrlWs = server.WsBase,
                InstrumentProvider = new InstrumentProviderConfig { LoadAll = true },
            }, runtime.Services);
            client.AttachSink(new RecordingExecutionSink());
            await client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
            return new Rig(server, runtime, client);
        }

        public async ValueTask DisposeAsync()
        {
            await Client.DisconnectAsync(CancellationToken.None);
            Client.Dispose();
            Runtime.Dispose();
            await Server.DisposeAsync();
        }
    }

    [Fact]
    public async Task A_mass_status_asks_about_pairs_whose_order_is_still_in_flight()
    {
        await using Rig rig = await Rig.ConnectAsync();
        Instrument btc = rig.Client.Instruments.Find(_btc)!;
        LimitOrder inflight = rig.Orders.Limit(_btc, OrderSide.Buy, btc.MakeQuantity(1m), btc.MakePrice(83_500m));
        inflight.Apply(new OrderSubmitted(inflight.ModuleHostId, inflight.StrategyId, inflight.MarketKey,
            inflight.ClientOrderId, _account, Guid.NewGuid(), TestTradingRuntime.Now, TestTradingRuntime.Now));
        rig.Runtime.TradingRuntime.Cache.AddOrder(inflight);

        // The cache counts the order as in flight, not open - the state a report taken between submission and
        // acceptance sees.
        Assert.Single(rig.Runtime.TradingRuntime.Cache.OrdersInflight(GateVenue.Venue));
        Assert.Empty(rig.Runtime.TradingRuntime.Cache.OrdersOpen(GateVenue.Venue));

        ExecutionMassStatus? status = await rig.Client.GenerateMassStatusAsync(null, CancellationToken.None);

        Assert.NotNull(status);
        Assert.NotEmpty(rig.Server.RequestsTo("/api/v4/spot/orders"));
        Assert.NotEmpty(status!.OrderReports);
        Assert.NotEmpty(status.FillReports);
    }

    [Fact]
    public async Task Bounded_reports_without_an_instrument_ask_about_pairs_whose_orders_have_closed()
    {
        await using Rig rig = await Rig.ConnectAsync();
        Instrument btc = rig.Client.Instruments.Find(_btc)!;
        LimitOrder closed = rig.Orders.Limit(_btc, OrderSide.Buy, btc.MakeQuantity(0.5m), btc.MakePrice(83_500m));
        TrackedOrders.PartFill(closed, _account, btc, 0.5m);
        rig.Runtime.TradingRuntime.Cache.AddOrder(closed);

        Assert.True(closed.IsClosed);
        Assert.Single(rig.Runtime.TradingRuntime.Cache.Orders(GateVenue.Venue));

        IReadOnlyList<OrderStatusReport> reports =
            await rig.Client.GenerateOrderStatusReportsAsync(null, null, null, openOnly: false, CancellationToken.None);
        IReadOnlyList<FillReport> fills =
            await rig.Client.GenerateFillReportsAsync(null, null, null, null, CancellationToken.None);

        Assert.NotEmpty(reports);
        Assert.NotEmpty(fills);
    }

    [Fact]
    public async Task A_cold_start_discovers_resting_pairs_from_the_venues_account_wide_listing()
    {
        await using Rig rig = await Rig.ConnectAsync(stubOpenOrders: true);

        IReadOnlyList<OrderStatusReport> reports =
            await rig.Client.GenerateOrderStatusReportsAsync(null, null, null, openOnly: true, CancellationToken.None);

        Assert.NotEmpty(rig.Server.RequestsTo("/api/v4/spot/open_orders"));
        Assert.NotEmpty(rig.Server.RequestsTo("/api/v4/spot/orders"));
        Assert.NotEmpty(reports);
    }
}