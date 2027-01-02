using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.TradingRuntime;
using Bytex.Live.Persistence;
using Bytex.Live.Sandbox;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests;

public sealed class Review42SettlementTests
{
    private sealed class Paper : IAsyncDisposable
    {
        private readonly TradingNode _node;
        private readonly ProbeStrategy _strategy;
        private readonly Instrument _instrument = new CryptoPerpetual(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("BTCUSDT-PERP"), new Venue("FAKE")),
            RawSymbol = new Symbol("BTCUSDT"), AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
            QuoteCurrency = Currencies.USDT, BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.USDT,
            PricePrecision = 2, SizePrecision = 3, PriceIncrement = new Price(.01m, 2), SizeIncrement = new Quantity(.001m, 3),
            MakerFee = 0m, TakerFee = 0m,
        });

        internal Paper(string? store, OmsType oms, decimal? basis = null, bool recovering = false)
        {
            Journal journal = new();
            PluginRegistry registry = new();
            registry.AddDataClientFactory(new FakeDataClientFactory(journal));
            registry.AddExecutionClientFactory(new SandboxExecutionClientFactory());
            SandboxExecutionClientConfig sandbox = new()
            {
                Venue = "FAKE", AccountType = AccountType.Margin, OmsType = oms,
                StartingBalances = ["10000 USDT"], MatchAgainstBook = false,
                Restore = basis is null ? null : new SandboxRestoreConfig
                {
                    Positions = [new SandboxRestoredPosition
                    {
                        MarketKey = _instrument.Id.ToString(), Side = PositionSide.Long, Quantity = 2m, AvgPx = basis.Value,
                    }],
                },
            };
            _node = new(new TradingNodeConfig
            {
                TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox, ModuleHostId = new ModuleHostId("PAPER-002") },
                DataClients = [new ClientEntry("FAKE", "FAKE-DATA", new FakeDataClientConfig())],
                ExecutionClients = [new ClientEntry("SANDBOX", "FAKE", sandbox)],
                Store = store is null ? null : new NodeStoreConfig { Directory = store, SaveInterval = TimeSpan.Zero },
                StartHalted = recovering,
                HeartbeatInterval = TimeSpan.Zero,
            }, registry);
            _node.AddInstrument(_instrument);
            _strategy = new("Probe-002", journal, [_instrument.Id]) { SubscribeTo = _instrument.Id };
            _node.AddStrategy(_strategy);
        }

        internal Task Start() => _node.StartAsync().WaitAsync(TimeSpan.FromSeconds(15));

        private void Quote(decimal bid) => _node.TradingRuntime.MarketDataService.Process(
            TestInstruments.Quote(_instrument, bid, bid + .01m, _node.TradingRuntime.Clock.Timestamp));

        internal Task Open(bool hedge) => _node.Loop.InvokeAsync(() =>
        {
            Quote(99.99m);
            _strategy.Submit(_strategy.Orders.Market(_instrument.Id, OrderSide.Buy, _instrument.MakeQuantity(1)));
            Quote(100m);
            _strategy.Submit(_strategy.Orders.Market(_instrument.Id, hedge ? OrderSide.Sell : OrderSide.Buy, _instrument.MakeQuantity(1)));
            Assert.Equal(hedge ? 2 : 1, _node.TradingRuntime.Cache.PositionsOpen().Count);
        });

        internal Task<(decimal Basis, decimal Realized, decimal Balance)> Close(bool hedge) => _node.Loop.InvokeAsync(() =>
        {
            var cache = _node.TradingRuntime.Cache;
            var leg = Assert.Single(cache.PositionsOpen(), p => p.IsLong);
            if (_node.TradingRuntime.OrderPolicy.TradingState == TradingState.Halted) { _node.Resume(); }
            Quote(110m);
            _strategy.Close(leg);
            Assert.True(leg.IsClosed, _strategy.OrderEvents.LastOrDefault()?.ToString());
            if (hedge) { Assert.Equal(-1m, Assert.Single(cache.PositionsOpen()).SignedQuantity); }
            else { Assert.Empty(cache.PositionsOpen()); }
            var venue = Assert.Single(_node.ExecutionClients);
            return (leg.AvgPxOpen, leg.RealizedPnl.Amount, cache.Account(venue.AccountId)!.Balances[Currencies.USDT].Total.Amount);
        });
        public ValueTask DisposeAsync() => _node.DisposeAsync();
    }

    [Fact]
    public async Task Issue2773_Closing_one_hedge_leg_settles_against_its_own_basis_after_restart()
    {
        string directory = Directory.CreateTempSubdirectory("bytex-hedged-").FullName;
        try
        {
            await using Paper control = new(null, OmsType.Hedging);
            await control.Start();
            await control.Open(true);
            var expected = await control.Close(true);
            Assert.Equal((100m, 10m, 10010m), expected);
            await using (Paper opening = new(directory, OmsType.Hedging))
            {
                await opening.Start();
                await opening.Open(true);
            }
            await using Paper restored = new(directory, OmsType.Hedging, recovering: true);
            await restored.Start();
            Assert.Equal(expected, await restored.Close(true));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task Issue2687_Manual_restore_preserves_a_weighted_cost_between_ticks_through_settlement()
    {
        await using Paper control = new(null, OmsType.Netting);
        await control.Start();
        await control.Open(false);
        var expected = await control.Close(false);
        Assert.Equal((100.005m, 19.99m, 10019.99m), expected);
        await using Paper restored = new(null, OmsType.Netting, expected.Basis);
        await restored.Start();
        Assert.Equal(expected, await restored.Close(false));
    }
}
