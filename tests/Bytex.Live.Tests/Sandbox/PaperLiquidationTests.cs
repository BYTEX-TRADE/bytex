using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Sandbox;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests.Sandbox;

// Why: a paper venue keeps its account under another id than the one the simulated exchange names itself. A liquidation
// that looks for the positions to close under the exchange's own id finds none, and then either closes the venue's net
// under whichever strategy traded last, or does nothing at all.
public sealed partial class SandboxExecutionClientTests
{
    private static CryptoPerpetual Perpetual() => new(new InstrumentSpec
    {
        Id = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP"),
        AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USDT, SettlementCurrency = Currencies.USDT,
        PricePrecision = 2, PriceIncrement = new Price(.01m, 2), SizePrecision = 3, SizeIncrement = new Quantity(.001m, 3),
        MarginInit = .05m, MarginMaint = .025m, MakerFee = 0m, TakerFee = 0m,
    });

    [Fact]
    public async Task A_paper_liquidation_closes_each_strategys_position()
    {
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", AccountType = AccountType.Margin, StartingBalances = ["2600 USDT"], Leverage = 20m,
        });
        CryptoPerpetual perpetual = Perpetual();
        h.TradingRuntime.Cache.AddInstrument(perpetual);
        ProbeStrategy second = new("Probe-002");
        h.TradingRuntime.ModuleHost.AddStrategy(second);
        second.Start();
        await h.ConnectAsync();
        void Quote(decimal price, int seconds)
        {
            UnixNanos ts = _t0.Add(TimeSpan.FromSeconds(seconds));
            h.Clock.SetTime(ts);
            h.TradingRuntime.MarketDataService.OnData(TestInstruments.Quote(perpetual, price, price, ts));
        }

        Quote(50_000m, 1);
        h.Strategy.Submit(h.Strategy.Orders.Market(perpetual.Id, OrderSide.Buy, perpetual.MakeQuantity(.5m)));
        second.Submit(second.Orders.Market(perpetual.Id, OrderSide.Buy, perpetual.MakeQuantity(.5m)));
        Assert.Equal(2, h.TradingRuntime.Cache.PositionsOpen(marketKey: perpetual.Id).Count);

        Quote(47_300m, 2);

        Assert.Equal(0m, h.Client.Exchange.NetPosition(perpetual.Id));
        Assert.Empty(h.TradingRuntime.Cache.PositionsOpen(marketKey: perpetual.Id));
    }

    [Fact]
    public async Task A_paper_liquidation_in_hedging_mode_closes_the_position_instead_of_opening_another()
    {
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", OmsType = OmsType.Hedging, AccountType = AccountType.Margin, StartingBalances = ["2600 USDT"], Leverage = 20m,
        });
        CryptoPerpetual perpetual = Perpetual();
        h.TradingRuntime.Cache.AddInstrument(perpetual);
        await h.ConnectAsync();
        void Quote(decimal price, int seconds)
        {
            UnixNanos ts = _t0.Add(TimeSpan.FromSeconds(seconds));
            h.Clock.SetTime(ts);
            h.TradingRuntime.MarketDataService.OnData(TestInstruments.Quote(perpetual, price, price, ts));
        }

        Quote(50_000m, 1);
        MarketOrder order = h.Strategy.Orders.Market(perpetual.Id, OrderSide.Buy, perpetual.MakeQuantity(1m));
        h.Strategy.Submit(order);
        Assert.Equal(OrderStatus.Filled, order.Status);

        Quote(47_300m, 2);

        Assert.Single(h.Client.Exchange.Liquidations);
        Assert.Equal(0m, h.Client.Exchange.NetPosition(perpetual.Id));
        Assert.Empty(h.TradingRuntime.Cache.PositionsOpen(marketKey: perpetual.Id));
    }

    [Fact]
    public async Task A_position_restored_into_a_paper_venue_is_liquidated()
    {
        CryptoPerpetual perpetual = Perpetual();
        using Harness h = new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", AccountType = AccountType.Margin, StartingBalances = ["2600 USDT"], Leverage = 20m,
            Restore = new SandboxRestoreConfig
            {
                Positions = [new() { MarketKey = perpetual.Id.Value, Side = PositionSide.Long, Quantity = 1m, AvgPx = 50_000m }],
            },
        });
        h.TradingRuntime.Cache.AddInstrument(perpetual);
        await h.ConnectAsync();
        h.TradingRuntime.OrderCoordinator.ReconcileMassStatus((await h.Client.GenerateMassStatusAsync(null, CancellationToken.None))!);
        Assert.Single(h.TradingRuntime.Cache.PositionsOpen(marketKey: perpetual.Id));

        UnixNanos ts = _t0.Add(TimeSpan.FromSeconds(2));
        h.Clock.SetTime(ts);
        h.TradingRuntime.MarketDataService.OnData(TestInstruments.Quote(perpetual, 47_300m, 47_300m, ts));

        Assert.Equal(0m, h.Client.Exchange.NetPosition(perpetual.Id));
        Assert.Empty(h.TradingRuntime.Cache.PositionsOpen(marketKey: perpetual.Id));
    }
}
