using Bytex.Core.TradingRuntime;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Live.Sandbox;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests;

// A trailing stop-limit restored into the paper venue must keep the distance between its trigger and its limit price.
// The restore gives both prices, so the distance is known; once the trail moves, the limit price must follow the trigger
// at that same distance rather than collapse onto the trigger.
public sealed class SandboxRestoreTrailingLimitTests
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(20);

    private static CryptoPerpetual Perp() => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("BTCUSDT-PERP"), new Venue("FAKE")),
        RawSymbol = new Symbol("BTCUSDT"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MakerFee = 0m,
        TakerFee = 0m,
    });

    private static readonly SandboxRestoreConfig LongWithTrailingStopLimit = new()
    {
        Positions = [new SandboxRestoredPosition { MarketKey = "bx-market:v2/FAKE/BTCUSDT-PERP", Side = PositionSide.Long, Quantity = 0.1m, AvgPx = 50_000m }],
        Orders =
        [
            // Trigger 49,900 trailing 100 below the bid; limit 100 below the trigger.
            new SandboxRestoredOrder
            {
                ClientOrderId = "O-TSL", MarketKey = "bx-market:v2/FAKE/BTCUSDT-PERP", Side = OrderSide.Sell, Type = OrderType.TrailingStopLimit, Quantity = 0.1m,
                TriggerPrice = 49_900m, Price = 49_800m, TrailingOffset = 100m, TrailingOffsetType = TrailingOffsetType.Price, ReduceOnly = true,
            },
        ],
    };

    [Fact(Skip = "BUG: #787 - a restored trailing stop-limit loses its limit offset")]
    public async Task A_restored_trailing_stop_limit_keeps_its_limit_offset_when_the_trail_moves()
    {
        Journal journal = new();
        PluginRegistry registry = new();
        FakeDataClientFactory dataFactory = new(journal);
        registry.AddDataClientFactory(dataFactory);
        registry.AddExecutionClientFactory(new SandboxExecutionClientFactory());
        Instrument instrument = Perp();

        await using TradingNode node = new(new TradingNodeConfig
        {
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox, ModuleHostId = new ModuleHostId("TESTER-001") },
            DataClients = [new ClientEntry("FAKE", "FAKE-DATA", new FakeDataClientConfig())],
            ExecutionClients = [new ClientEntry("SANDBOX", "FAKE", new SandboxExecutionClientConfig
            {
                Venue = "FAKE",
                AccountType = AccountType.Margin,
                OmsType = OmsType.Netting,
                StartingBalances = ["10000 USDT"],
                DefaultLeverage = 5m,
                Restore = LongWithTrailingStopLimit,
            })],
            HeartbeatInterval = TimeSpan.Zero,
        }, registry);
        node.AddInstrument(instrument);
        ProbeStrategy strategy = new("Probe-001", journal, [instrument.Id]) { SubscribeTo = instrument.Id };
        node.AddStrategy(strategy);
        await node.StartAsync().WaitAsync(_timeout);
        FakeDataClient data = dataFactory.Created.Single().Client;

        // The bid rises to 50,100: the trail moves the trigger up to 50,000, and the limit should follow to 49,900.
        int seen = await node.Loop.InvokeAsync(() => strategy.Quotes.Count).WaitAsync(_timeout);
        data.Emit(TestInstruments.Quote(instrument, 50_100m, 50_101m, node.TradingRuntime.Clock.Timestamp));
        DateTime deadline = DateTime.UtcNow + _timeout;
        while (await node.Loop.InvokeAsync(() => strategy.Quotes.Count).WaitAsync(_timeout) == seen && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Order tsl = (await node.Loop.InvokeAsync(() => node.TradingRuntime.Cache.Order(new ClientOrderId("O-TSL"))).WaitAsync(_timeout))!;
        Assert.Equal(50_000m, tsl.TriggerPrice!.Value.Value);
        Assert.Equal(49_900m, tsl.Price!.Value.Value);
    }
}
