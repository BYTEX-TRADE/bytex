using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// Why: R3.10. An order held here is triggered by the price it names, and nothing else asks the venue for that price:
// a strategy that trades on bars has subscribed to no quotes, and its held stop would wait on a stream nobody opened.
public class OrderEmulationFeedTests
{
    private static (TradingRuntimeHarness, ProbeStrategy, RecordingDataClient) Started()
    {
        TradingRuntimeHarness h = new();
        RecordingDataClient data = new(h.TradingRuntime.Services, TestIds.Binance);
        h.TradingRuntime.AddDataClient(data);
        return (h, h.StartWithStrategy(), data);
    }

    private static StopMarketOrder Held(ProbeStrategy strategy, TriggerType trigger) =>
        strategy.Factory.StopMarket(TestIds.BtcUsdt, OrderSide.Sell, Quantity.Parse("1.000"), Price.Parse("49000.00"), emulationTrigger: trigger);

    [Theory]
    [InlineData(TriggerType.BidAsk, typeof(SubscribeQuoteTicks))]
    [InlineData(TriggerType.LastPrice, typeof(SubscribeTradeTicks))]
    [InlineData(TriggerType.MarkPrice, typeof(SubscribeMarkPrices))]
    [InlineData(TriggerType.IndexPrice, typeof(SubscribeIndexPrices))]
    public void A_held_order_asks_for_the_price_that_triggers_it(TriggerType trigger, Type subscribe)
    {
        (TradingRuntimeHarness h, ProbeStrategy strategy, RecordingDataClient data) = Started();
        using TradingRuntimeHarness _ = h;

        strategy.DoSubmit(Held(strategy, trigger));

        Assert.IsType(subscribe, Assert.Single(data.Subscriptions));
    }

    // The cache keeps the last price it saw, so a stream closed when one order left would have the next order judged
    // against a price that stopped moving.
    [Fact]
    public void The_stream_is_asked_for_once_and_stays_open_after_the_order_leaves()
    {
        (TradingRuntimeHarness h, ProbeStrategy strategy, RecordingDataClient data) = Started();
        using TradingRuntimeHarness _ = h;
        StopMarketOrder first = Held(strategy, TriggerType.BidAsk);

        strategy.DoSubmit(first);
        strategy.DoCancel(first);
        strategy.DoSubmit(Held(strategy, TriggerType.BidAsk));

        Assert.Single(data.Subscriptions);
        Assert.Empty(data.Unsubscriptions);
    }

    [Fact]
    public void A_held_order_asks_for_the_instrument_it_watches()
    {
        (TradingRuntimeHarness h, ProbeStrategy strategy, RecordingDataClient data) = Started();
        using TradingRuntimeHarness _ = h;

        strategy.DoSubmit(strategy.Factory.StopMarket(TestIds.BtcUsdt, OrderSide.Sell, Quantity.Parse("1.000"), Price.Parse("2000.00"),
            emulationTrigger: TriggerType.BidAsk, triggerMarketKey: TestIds.EthUsdt));

        Assert.Equal(TestIds.EthUsdt, Assert.IsType<SubscribeQuoteTicks>(Assert.Single(data.Subscriptions)).MarketKey);
    }

    [Fact]
    public void A_held_order_does_not_take_the_subscription_of_a_client_that_has_to_be_named()
    {
        TradingRuntimeHarness h = new();
        using TradingRuntimeHarness _ = h;
        RecordingDataClient named = new(h.TradingRuntime.Services, venue: null, clientId: "FEED");
        h.TradingRuntime.AddDataClient(named);
        ProbeStrategy strategy = h.StartWithStrategy();

        strategy.DoSubmit(Held(strategy, TriggerType.BidAsk));
        h.TradingRuntime.MarketDataService.Execute(new SubscribeQuoteTicks(TestIds.BtcUsdt, named.ClientId, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Single(named.Subscriptions);
    }

    [Fact]
    public void A_held_order_restored_from_the_cache_asks_again()
    {
        (TradingRuntimeHarness h, ProbeStrategy strategy, RecordingDataClient data) = Started();
        using TradingRuntimeHarness _ = h;
        strategy.DoSubmit(Held(strategy, TriggerType.BidAsk));

        h.TradingRuntime.OrderCoordinator.Stop();
        h.TradingRuntime.OrderCoordinator.Reset();
        h.TradingRuntime.MarketDataService.Stop();
        h.TradingRuntime.MarketDataService.Reset();
        data.Subscriptions.Clear();
        h.TradingRuntime.MarketDataService.Start();
        h.TradingRuntime.OrderCoordinator.Start();

        Assert.IsType<SubscribeQuoteTicks>(Assert.Single(data.Subscriptions));
    }
}
