using Bytex.Backtest.Tests.Support;
using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.TradingRuntime;

namespace Bytex.Backtest.Tests;

public sealed class HyphenatedVenueTests
{
    private static TieredMarginModel Tiers() => new(
    [
        new MarginTier(0m, 0.05m, 0.025m),
        new MarginTier(100_000m, 0.25m, 0.125m),
    ]);

    [Fact]
    public void Custom_margin_model_on_base_venue_does_not_overwrite_hyphenated_venue_account()
    {
        Venue perpVenue = new("BINANCE-PERP");
        Venue baseVenue = new("BINANCE");
        Instrument perpBtc = TestInstruments.Perp(perpVenue);
        Instrument spotBtc = TestInstruments.Spot(baseVenue);

        BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "hyphen-margin-isolation",
            TradingRuntime = new TradingRuntimeConfig
            {
                Environment = TradingEnvironment.Backtest,
                LoadState = false,
                SaveState = false,
            },
        });

        engine.AddInstrument(perpBtc);
        engine.AddInstrument(spotBtc);

        // Add hyphenated venue first with default margin model, then base venue with tiered margin model.
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = perpVenue,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(20_000m, Currencies.USDT)],
            DefaultLeverage = 20m,
            MarginModel = RateMarginModel.Default,
        });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = baseVenue,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(20_000m, Currencies.USDT)],
            DefaultLeverage = 20m,
            MarginModel = Tiers(),
        });

        ScriptedStrategy strategy = new(new ScriptedStrategyConfig
        {
            StrategyId = SimHarness.StrategyId,
            QuoteSubscriptions = [perpBtc.Id],
        });
        engine.AddStrategy(strategy);

        Order? order = null;
        engine.AddData([
            Scripted.Quote(perpBtc, 1000, 49_000m, 49_000m),
            Scripted.Quote(perpBtc, 2000, 49_000m, 49_000m),
        ]);
        strategy.At(Scripted.Ms(1500), s =>
            order = s.Submit<Order>(s.Orders.Market(perpBtc.Id, OrderSide.Buy, perpBtc.MakeQuantity(3m))));

        engine.Run();

        Assert.NotNull(order);
        Assert.DoesNotContain(order!.Events, e => e is OrderDenied);
        Assert.Equal(OrderStatus.Filled, order.Status);
    }
}
