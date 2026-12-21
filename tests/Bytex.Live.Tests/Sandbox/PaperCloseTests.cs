using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Timing;
using Bytex.Core.Trading;
using Bytex.Core.TradingRuntime;
using Bytex.Data;
using Bytex.Live.Sandbox;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests.Sandbox;

public sealed class PaperCloseTests : IDisposable
{
    private static readonly UnixNanos Start = UnixNanos.FromSeconds(1_700_000_000);
    private static readonly UnixNanos Stop = Start.Add(TimeSpan.FromMinutes(1));
    private static readonly FeeSettings Fees = new() { Mode = FeeSettings.FixedMode, PerFill = 0.1m };
    private readonly CurrencyPair[] _markets = [TestInstruments.BtcUsdt(), TestInstruments.Spot("BINANCE", "ETHUSDT")];
    private readonly string _root = Directory.CreateTempSubdirectory("bytex-paper-close-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    public async Task Lab_cancels_resting_orders_and_matches_both_Paper_exits_at_the_last_quote(int? chunk)
    {
        var clock = new TestClock(Start);
        using var runtime = new TradingRuntime(new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox }, clock);
        foreach (var market in _markets) { runtime.Cache.AddInstrument(market); }
        var client = new SandboxExecutionClient(new ClientId("BINANCE-SANDBOX"),
            new() { Venue = "BINANCE", StartingBalances = ["10000 USDT"], Fees = Fees }, runtime.Services);
        runtime.OrderCoordinator.RegisterClient(client);
        var strategy = new Hold(_markets);
        runtime.ModuleHost.AddStrategy(strategy);
        await client.ConnectAsync(default);
        runtime.Start();
        foreach (var market in _markets) { runtime.MarketDataService.OnData(TestInstruments.Quote(market, 99m, 100m, Start)); }
        clock.SetTime(Stop);
        foreach (var market in _markets) { runtime.MarketDataService.OnData(TestInstruments.Quote(market, 104m, 105m, Stop)); }
        runtime.OrderPolicy.SetTradingState(TradingState.Reducing);
        ShutdownHelper.Flatten(strategy, runtime, cancelOrders: true, closePositions: true);
        runtime.Stop();
        client.Dispose();
        Assert.Empty(runtime.Cache.OrdersOpen());
        Assert.Empty(runtime.Cache.PositionsOpen());
        Assert.Equal(4, strategy.Fills.Count);

        var result = await Lab(close: true, chunk);
        Assert.True(result.ClosePositionsAtEnd);
        Assert.Equal(2, result.Orders.Count(o => o.Status == OrderStatus.Canceled));
        Assert.Equal(4, result.Fills.Count);
        Assert.Equal(2, result.Positions.Count);
        Assert.All(result.Positions, position => Assert.Equal("shutdown", position.ExitReason));
        Assert.All(result.Fills, fill =>
        {
            var actual = Assert.Single(strategy.Fills, p => p.MarketKey == fill.MarketKey && p.OrderSide == fill.Side);
            Assert.Equal(actual.LastPx, fill.LastPx);
            Assert.Equal(actual.LastQty, fill.LastQty);
            Assert.Equal(actual.Commission, fill.Commission);
            Assert.Equal(actual.EventTime, fill.EventTime);
            Assert.Equal(fill.Side == OrderSide.Buy ? 100m : 104m, fill.LastPx.Value);
        });
        var terminal = Assert.Single(result.EquityCurves[Currencies.USDT], point => point.Timestamp == Stop);
        Assert.Equal(10007.6m, terminal.Equity);
    }

    [Fact]
    public async Task Ordinary_lab_end_leaves_both_positions_open()
    {
        var result = await Lab(close: false, chunk: null);
        using var report = JsonDocument.Parse(ReportWriter.ToJson(result));
        Assert.False(report.RootElement.TryGetProperty("closePositionsAtEnd", out _));
        Assert.Equal(2, result.Fills.Count);
        Assert.Equal(2, result.Positions.Count);
        Assert.All(result.Positions, position => Assert.Null(position.TsClosed));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    public async Task A_partial_terminal_fill_refuses_the_run_and_publishes_no_report(int? chunk)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Lab(close: true, chunk, bidSize: 0.25m));
        Assert.Contains("available prices and liquidity", error.Message);
        Assert.False(Directory.Exists(Path.Combine(_root, "reports")));
    }

    private async Task<BacktestResult> Lab(bool close, int? chunk, decimal bidSize = 10m)
    {
        string path = Path.Combine(_root, "catalog");
        var archive = new MarketArchive(path);
        await archive.WriteInstrumentsAsync(_markets);
        foreach (var market in _markets)
        {
            await archive.WriteQuoteTicksAsync([
                TestInstruments.Quote(market, 99m, 100m, Start),
                TestInstruments.Quote(market, 104m, 105m, Stop) with { BidSize = market.MakeQuantity(bidSize) },
            ]);
        }

        var provider = new HoldProvider(_markets);
        var node = new BacktestNode();
        node.Registry.AddStrategyProvider(provider);
        return await node.RunAsync(new BacktestRunConfig
        {
            Venues = [new() { Venue = "BINANCE", StartingBalances = ["10000 USDT"], LiveBook = true, Fees = Fees }],
            Data = _markets.Select(m => new BacktestDataConfig { CatalogPath = path, DataKind = "quotes", MarketKey = m.Id }).ToArray(),
            Strategies = [new StrategyDefinition(provider.Id, "hold", JsonSerializer.SerializeToElement(new { }))],
            OutputDirectory = Path.Combine(_root, "reports"),
            ChunkSize = chunk,
            ClosePositionsAtEnd = close,
        });
    }

    private sealed class HoldProvider(CurrencyPair[] markets) : IStrategyProvider
    {
        public string Id => "tests.hold";
        public IReadOnlyList<StrategyDescriptor> Describe() => [new("hold", "Hold", null, null)];
        public ValidationResult Validate(StrategyDefinition definition) => ValidationResult.Valid;
        public Strategy Create(StrategyDefinition definition) => new Hold(markets);
    }

    private sealed class Hold(CurrencyPair[] markets) : Strategy(new StrategyConfig { StrategyId = new StrategyId("Hold-001") })
    {
        public List<OrderFilled> Fills { get; } = [];

        protected override void OnStart()
        {
            foreach (var market in markets) { SubscribeQuoteTicks(market.Id); }
        }

        protected override void OnQuoteTick(QuoteTick tick)
        {
            if (tick.EventTime != PaperCloseTests.Start) { return; }
            var market = markets.Single(m => m.Id == tick.MarketKey);
            SubmitOrder(OrderFactory.Market(market.Id, OrderSide.Buy, market.MakeQuantity(1)));
            SubmitOrder(OrderFactory.Limit(market.Id, OrderSide.Buy, market.MakeQuantity(1), market.MakePrice(80m)));
        }

        protected override void OnOrderEvent(OrderEvent e)
        {
            if (e is OrderFilled fill) { Fills.Add(fill); }
        }
    }

    [Fact]
    public async Task Shutdown_flattens_multiple_strategies_sharing_a_tag_without_client_order_id_collision_and_preserves_compact_ids()
    {
        var clock = new TestClock(Start);
        using var runtime = new TradingRuntime(new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox }, clock);
        foreach (var market in _markets) { runtime.Cache.AddInstrument(market); }
        var client = new SandboxExecutionClient(new ClientId("BINANCE-SANDBOX"),
            new() { Venue = "BINANCE", StartingBalances = ["10000 USDT"], Fees = Fees }, runtime.Services);
        runtime.OrderCoordinator.RegisterClient(client);

        // Alpha-001 and Beta-001 share StrategyId.Tag == "001" and each submit 1 entry order;
        // Gamma-002 uses compact client order IDs (OrderIdTag = "CPT", UseHyphensInClientOrderIds = false).
        var alpha = new SingleMarketHold("Alpha-001", _markets[0]);
        var beta = new SingleMarketHold("Beta-001", _markets[1]);
        var gammaMarket = TestInstruments.Spot("BINANCE", "SOLUSDT");
        runtime.Cache.AddInstrument(gammaMarket);
        var gamma = new SingleMarketHold("Gamma-002", gammaMarket, orderIdTag: "CPT", useHyphens: false);

        runtime.ModuleHost.AddStrategy(alpha);
        runtime.ModuleHost.AddStrategy(beta);
        runtime.ModuleHost.AddStrategy(gamma);
        client.AttachDurableStore(Path.Combine(_root, "durable"), startHalted: false, () => { }, () => false);
        await client.ConnectAsync(default);
        client.OnHostReconciled();
        runtime.Start();

        foreach (var market in new[] { _markets[0], _markets[1], gammaMarket })
        {
            runtime.MarketDataService.OnData(TestInstruments.Quote(market, 99m, 100m, Start));
        }
        Assert.Equal(3, runtime.Cache.PositionsOpen().Count);

        clock.SetTime(Stop);
        foreach (var market in new[] { _markets[0], _markets[1], gammaMarket })
        {
            runtime.MarketDataService.OnData(TestInstruments.Quote(market, 104m, 105m, Stop));
        }

        runtime.OrderPolicy.SetTradingState(TradingState.Reducing);
        ShutdownHelper.Flatten(alpha, runtime, cancelOrders: true, closePositions: true);
        ShutdownHelper.Flatten(beta, runtime, cancelOrders: true, closePositions: true);

        var gammaPos = Assert.Single(runtime.Cache.PositionsOpen(strategyId: gamma.StrategyId));
        var gammaClose = client.CloseSandboxPosition(runtime, gammaPos);

        Assert.Empty(runtime.Cache.PositionsOpen());
        Assert.DoesNotContain("-", gammaClose.ClientOrderId.Value);
        Assert.Contains("CPT", gammaClose.ClientOrderId.Value, StringComparison.Ordinal);

        var alphaClose = Assert.Single(runtime.Cache.Orders(strategyId: alpha.StrategyId), o => o.IsReduceOnly);
        var betaClose = Assert.Single(runtime.Cache.Orders(strategyId: beta.StrategyId), o => o.IsReduceOnly);
        Assert.NotEqual(alphaClose.ClientOrderId, betaClose.ClientOrderId);
        Assert.Equal(OrderStatus.Filled, alphaClose.Status);
        Assert.Equal(OrderStatus.Filled, betaClose.Status);
        Assert.Equal(OrderStatus.Filled, gammaClose.Status);

        runtime.Stop();
        client.Dispose();
    }

    private sealed class SingleMarketHold(string id, CurrencyPair market, string? orderIdTag = null, bool useHyphens = true)
        : Strategy(new StrategyConfig { StrategyId = new StrategyId(id), OrderIdTag = orderIdTag, UseHyphensInClientOrderIds = useHyphens })
    {
        protected override void OnStart() => SubscribeQuoteTicks(market.Id);

        protected override void OnQuoteTick(QuoteTick tick)
        {
            if (tick.EventTime != PaperCloseTests.Start) { return; }
            SubmitOrder(OrderFactory.Market(market.Id, OrderSide.Buy, market.MakeQuantity(1)));
        }
    }
}
