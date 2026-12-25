using Bytex.Core.Adapters;
using Bytex.Core.Common;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Bytex.Cli.Tests.Support;

// A plugin for the real executable: a venue that answers a closing order a moment after it was sent, as every real
// venue does, and a strategy that buys once.
public sealed class SlowVenuePlugin : IPlugin
{
    public string Id => "bytex.tests.slowvenue";

    public string Version => "1.0";

    public void Register(IPluginRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.AddExecutionClientFactory(new SlowVenueFactory());
    }
}

public sealed record SlowVenueConfig : ExecutionClientConfig;

public sealed class SlowVenueFactory : IExecutionClientFactory
{
    public string Name => "SLOWVENUE";

    public Type ConfigType => typeof(SlowVenueConfig);

    public IExecutionClient Create(ClientId clientId, ExecutionClientConfig config, TradingRuntimeServices services) =>
        new SlowVenueClient(clientId, services);
}

internal sealed class SlowVenueClient(ClientId clientId, TradingRuntimeServices services)
    : ExecutionClientBase(clientId, new Venue("SLOW"), new AccountId("SLOW-001"), AccountType.Cash, null, OmsType.Netting, services)
{
    /// <summary>Well inside the two seconds a node waits for acknowledgements on its way down.</summary>
    private static readonly TimeSpan _answerDelay = TimeSpan.FromMilliseconds(500);

    public static MarketKey Instrument { get; } = new(new Symbol("BTCUSDT"), new Venue("SLOW"));

    public override Task ConnectAsync(CancellationToken ct)
    {
        ((Bytex.Core.Caching.Cache)Services.Cache).AddInstrument(new CurrencyPair(new InstrumentSpec
        {
            Id = Instrument,
            RawSymbol = Instrument.Symbol,
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = 2,
            SizePrecision = 5,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.00001m, 5),
        }));
        GenerateAccountState(
            [AccountBalance.Unlocked(new Money(1_000_000m, Currencies.USDT)), AccountBalance.Unlocked(new Money(10m, Currencies.BTC))],
            [], reported: true, Clock.Timestamp);
        NotifyConnected();
        return Task.CompletedTask;
    }

    public override Task SubmitOrderAsync(SubmitOrder command, CancellationToken ct)
    {
        var order = command.Order;
        VenueOrderId venueOrderId = new("V-" + order.ClientOrderId.Value);
        GenerateOrderSubmitted(order.StrategyId, order.MarketKey, order.ClientOrderId, Clock.Timestamp);

        void Fill()
        {
            GenerateOrderAccepted(order.StrategyId, order.MarketKey, order.ClientOrderId, venueOrderId, Clock.Timestamp);
            GenerateOrderFilled(order.StrategyId, order.MarketKey, order.ClientOrderId, venueOrderId, null,
                new TradeId("T-" + order.ClientOrderId.Value), order.Side, order.Type, order.Quantity,
                new Price(30_000m, 2), Currencies.USDT, Money.Zero(Currencies.USDT), LiquiditySide.Taker, Clock.Timestamp);
        }

        if (order.Side == OrderSide.Buy)
        {
            Fill();
        }
        else
        {
            _ = Task.Delay(_answerDelay, CancellationToken.None).ContinueWith(_ => Fill(), TaskScheduler.Default);
        }

        return Task.CompletedTask;
    }

    public override Task ModifyOrderAsync(ModifyOrder command, CancellationToken ct) => Task.CompletedTask;

    public override Task CancelOrderAsync(CancelOrder command, CancellationToken ct) => Task.CompletedTask;
}

public sealed class BuyOnceStrategy(StrategyConfig config) : Strategy(config)
{
    protected override void OnStart() =>
        SubmitOrder(OrderFactory.Market(SlowVenueClient.Instrument, OrderSide.Buy, new Quantity(0.1m, 5)));
}
