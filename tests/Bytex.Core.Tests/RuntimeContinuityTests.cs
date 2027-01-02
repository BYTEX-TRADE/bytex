using Bytex.Core.Caching;
using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Timing;
using Bytex.Core.Trading;

namespace Bytex.Core.Tests;

public sealed class RuntimeContinuityTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Issue3062_Cancellation_or_replacement_invalidates_already_due_callbacks(bool replace, bool repeat)
    {
        TestClock clock = new();
        List<string> called = [];
        clock.SetTimeAlert("first", UnixNanos.FromSeconds(1), _ =>
        {
            if (replace) { clock.SetTimeAlert("other", UnixNanos.FromSeconds(3), _ => called.Add("replacement")); }
            else { clock.CancelTimer("other"); }
        });
        if (repeat) { clock.SetTimer("other", TimeSpan.FromSeconds(1), callback: _ => called.Add("stale")); }
        else { clock.SetTimeAlert("other", UnixNanos.FromSeconds(1), _ => called.Add("stale")); }
        foreach (var item in clock.AdvanceTime(UnixNanos.FromSeconds(2))) { item.Handle(); }
        Assert.Empty(called);
        foreach (var item in clock.AdvanceTime(UnixNanos.FromSeconds(3))) { item.Handle(); }
        Assert.Equal(replace ? new[] { "replacement" } : Array.Empty<string>(), called);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue3062_Dispatched_live_alert_can_still_be_cancelled(bool all)
    {
        TaskCompletionSource<TimeEventHandler> queued = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using LiveClock clock = new(handler => queued.TrySetResult(handler));
        int count = 0;
        clock.SetTimeAlert("queued", clock.Timestamp, _ => count++);
        var pending = await queued.Task.WaitAsync(TimeSpan.FromSeconds(10));
        if (all) { clock.CancelTimers(); } else { clock.CancelTimer("queued"); }
        pending.Handle();
        Assert.Equal(0, count);
    }

    [Fact]
    public void Issue3062_Duplicate_delivery_cannot_consume_the_next_periodic_callback()
    {
        TestClock clock = new();
        List<UnixNanos> seen = [];
        clock.SetTimer("repeat", TimeSpan.FromSeconds(1), callback: e => seen.Add(e.EventTime));
        var due = clock.AdvanceTime(UnixNanos.FromSeconds(2));
        due[0].Handle();
        due[0].Handle();
        due[1].Handle();
        Assert.Equal([UnixNanos.FromSeconds(1), UnixNanos.FromSeconds(2)], seen);
    }

    private static UnixNanos Minute(int i) => UnixNanos.FromSeconds(i * 60L);

    [Fact]
    public void Issue2788_Another_source_cannot_force_a_partial_close_ahead_of_the_provider()
    {
        TestClock clock = new();
        List<Bar> bars = [];
        var series = new TimeBarAggregator(TestInstruments.BtcUsdt(),
            new CandleSeries(TestIds.BtcUsdt, new SamplingRule(5, SamplingMethod.Minute, PriceType.Last), CandleOrigin.Computed),
            bars.Add, clock);
        series.Start();
        for (int i = 1; i < 5; i++) { series.HandleBar(Close(i)); }
        foreach (var t in clock.AdvanceTime(Minute(5))) { t.Handle(); }
        var later = Minute(5).AddNanos(1);
        series.HandleTradeTick(new TradeTick(TestIds.BtcUsdt, new Price(120, 2), Quantity.Parse("2"),
            AggressorSide.Buyer, new TradeId("later"), later, later));
        series.HandleBar(Close(6, SamplingMethod.Second));
        Assert.Empty(bars);
        series.HandleBar(Close(5));
        Assert.Equal(5m, Assert.Single(bars).Volume.Value);
        foreach (var t in clock.AdvanceTime(Minute(10))) { t.Handle(); }
        Assert.Equal((120m, 2m), (bars[1].Close.Value, bars[1].Volume.Value));
    }

    private static Bar Close(int minute, SamplingMethod kind = SamplingMethod.Minute)
    {
        CandleSeries source = new(TestIds.BtcUsdt, new SamplingRule(1, kind, PriceType.Last), CandleOrigin.Provider);
        Price price = new(100 + minute, 2);
        return new(source, price, price, price, price, Quantity.Parse("1"), Minute(minute), Minute(minute));
    }

    [Fact]
    public void Issue2786_Replayed_quotes_and_event_bars_ignore_delivery_time_but_preserve_real_multiplicity()
    {
        Cache cache = new();
        Bar tick = Close(1, SamplingMethod.Tick);
        QuoteTick quote = new(TestIds.BtcUsdt, tick.Close, new Price(102, 2), tick.Volume, tick.Volume, Minute(1), Minute(1));
        cache.AddQuoteTick(quote);
        cache.AddBar(tick);
        cache.AddBar(tick);
        for (int i = 2; i < 5; i++)
        {
            cache.MergeHistory([quote with { CreatedTime = Minute(i) },
                quote with { CreatedTime = Minute(i), AskSize = Quantity.Parse("3") },
                tick with { CreatedTime = Minute(i) }, tick with { CreatedTime = Minute(i) }]);
        }
        Assert.Equal(2, cache.QuoteTicks(quote.MarketKey).Count);
        Assert.Contains(quote, cache.QuoteTicks(quote.MarketKey));
        Assert.Equal(2, cache.BarCount(tick.CandleSeries));
        Assert.All(cache.Bars(tick.CandleSeries), b => Assert.Equal(tick, b));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue2788_Quiet_final_interval_publishes_prior_window_once_when_watermark_moves(bool nextBar)
    {
        TestClock clock = new();
        List<Bar> bars = [];
        CandleSeries five = new(TestIds.BtcUsdt, new SamplingRule(5, SamplingMethod.Minute, PriceType.Last), CandleOrigin.Computed);
        TimeBarAggregator series = new(TestInstruments.BtcUsdt(), five, bars.Add, clock);
        series.Start();
        for (int i = 1; i < 5; i++) { series.HandleBar(Close(i)); }
        foreach (var t in clock.AdvanceTime(Minute(5))) { t.Handle(); }
        Assert.Empty(bars);
        if (nextBar) { series.HandleBar(Close(6)); }
        foreach (var t in clock.AdvanceTime(Minute(10))) { t.Handle(); }
        Bar first = Assert.Single(bars);
        Assert.Equal((Minute(5), 104m, 4m), (first.EventTime, first.Close.Value, first.Volume.Value));
        Assert.Equal(0, series.Incomplete);
        if (nextBar)
        {
            series.HandleBar(Close(10));
            Assert.Equal(2, bars.Count);
            Assert.Equal((106m, 110m, 2m), (bars[1].Open.Value, bars[1].Close.Value, bars[1].Volume.Value));
        }
    }

    [Fact]
    public void Issue3487_Negative_prices_cannot_offset_another_instruments_exposure()
    {
        RiskHarness h = new();
        foreach (var m in new[] { TestInstruments.BtcUsdt(), TestInstruments.EthUsdt() })
        {
            h.Cache.AddInstrument(m);
            h.AddPosition(m, OrderSide.Buy, "2", "10.00", "pos-" + m.Id);
            var mid = m.Id == TestIds.BtcUsdt ? -10m : 50m;
            h.Cache.AddQuoteTick(new QuoteTick(m.Id, new Price(mid - 1, 2), new Price(mid + 1, 2),
                Quantity.Parse("1"), Quantity.Parse("1"), Minute(1), Minute(1)));
        }
        Assert.Equal(20m, h.Portfolio.NetExposure(TestIds.BtcUsdt)!.Value.Amount);
        Assert.Equal(120m, h.Portfolio.NetExposures(TestIds.Binance)[Currencies.USDT].Amount);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(1, false)]
    public void Issue5888_Account_market_cap_counts_a_market_once_even_with_two_open_legs(int cap, bool allowed)
    {
        RiskHarness h = new(new OrderPolicyConfig { Limits = new RiskLimits { MaxOpenPositions = cap } });
        var btc = TestInstruments.BtcUsdt();
        h.Cache.AddInstrument(btc);
        h.Cache.AddInstrument(TestInstruments.EthUsdt());
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 1_000_000m, 0m))));
        h.AddPosition(btc, OrderSide.Buy, "1.000", "50000.00", "leg-a");
        var second = TestOrders.Market("leg-b", btc.Id, OrderSide.Buy, "1.000", new StrategyId("OTHER-002"));
        h.Cache.AddPosition(new Bytex.Core.Model.Positions.Position(btc,
            TestEvents.Filled(second, "trade-b", "1.000", "50000.00", positionId: new PositionId("leg-b"))));
        Assert.Equal(2, h.Cache.PositionsOpenCount());
        Assert.Equal(2, h.Cache.PositionsOpen().Select(p => p.StrategyId).Distinct().Count());
        h.Submit(TestOrders.Limit("eth", TestIds.EthUsdt, OrderSide.Buy, "1.000", "2500.00"));
        Assert.Equal(allowed, h.Forwarded.Count == 1);
        if (!allowed) { Assert.StartsWith("POSITION_CAP", Assert.Single(h.Denied).Reason, StringComparison.Ordinal); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue2571_Dispose_visits_remaining_modules_and_clears_registrations_when_a_child_throws(bool clear)
    {
        using TradingRuntimeHarness h = new();
        var host = h.TradingRuntime.ModuleHost;
        var modules = Enumerable.Range(1, 3).Select(i => new ProbeRuntimeModule(
            new RuntimeModuleConfig { RuntimeModuleId = new RuntimeModuleId($"dispose-{i}") })).ToArray();
        modules[1].ThrowIn = "OnDispose";
        foreach (var module in modules) { host.AddRuntimeModule(module); }
        var error = Assert.Throws<InvalidOperationException>(() => { if (clear) { host.Clear(); } else { host.Dispose(); } });
        Assert.Contains("OnDispose", error.Message);
        Assert.Empty(host.RuntimeModules);
        Assert.All(modules, m => Assert.Single(m.Calls, name => name == "OnDispose"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue5918_Scheduling_never_exempts_account_caps_or_ordinary_orders(bool scheduled)
    {
        using TradingRuntimeHarness h = new(new OrderPolicyConfig
        {
            MaxNotionalPerOrder = new Dictionary<MarketKey, decimal> { [TestIds.BtcUsdt] = scheduled ? 150m : 300m },
        });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt(maxQuantity: Quantity.Parse("1.000")));
        TwapSchedule schedule = new(new TwapScheduleConfig { Horizon = TimeSpan.FromSeconds(2), Interval = TimeSpan.FromSeconds(1) });
        h.TradingRuntime.ModuleHost.AddOrderSchedule(schedule);
        var strategy = h.StartWithStrategy();
        var parent = strategy.Factory.Limit(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("2.000"),
            Price.Parse("100.00"), orderScheduleId: scheduled ? schedule.OrderScheduleId : null);
        strategy.DoSubmit(parent);
        Assert.Equal(OrderStatus.Denied, parent.Status);
        Assert.Empty(h.Client.Commands.OfType<SubmitOrder>());
    }

    [Fact]
    public void Issue5918_Unknown_market_price_cannot_bypass_an_account_cap()
    {
        using TradingRuntimeHarness h = new(new OrderPolicyConfig
        {
            MaxNotionalPerOrder = new Dictionary<MarketKey, decimal> { [TestIds.BtcUsdt] = 100m },
        });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        TwapSchedule schedule = new();
        h.TradingRuntime.ModuleHost.AddOrderSchedule(schedule);
        var strategy = h.StartWithStrategy();
        var parent = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("2.000"),
            orderScheduleId: schedule.OrderScheduleId);
        strategy.DoSubmit(parent);
        Assert.Equal(OrderStatus.Denied, parent.Status);
        Assert.Empty(schedule.Working);
        Assert.Empty(h.Client.Commands.OfType<SubmitOrder>());
    }

    [Theory]
    [InlineData(2, "2.000", 2)]
    [InlineData(1, "2.000", 0)]
    [InlineData(2, "2.001", 0)]
    public void Issue5918_Venue_maximum_is_enforced_on_each_slice(int seconds, string size, int expected)
    {
        using TradingRuntimeHarness h = new();
        h.Cache.AddInstrument(TestInstruments.BtcUsdt(maxQuantity: Quantity.Parse("1.000"), maxNotional: Money.Parse("110 USDT")));
        TwapSchedule schedule = new(new TwapScheduleConfig { Horizon = TimeSpan.FromSeconds(seconds), Interval = TimeSpan.FromSeconds(1) });
        h.TradingRuntime.ModuleHost.AddOrderSchedule(schedule);
        var strategy = h.StartWithStrategy();
        var parent = strategy.Factory.Limit(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse(size),
            Price.Parse("100.00"), orderScheduleId: schedule.OrderScheduleId);
        strategy.DoSubmit(parent);
        foreach (var timer in h.Clock.AdvanceTime(h.Clock.Timestamp.Add(TimeSpan.FromSeconds(3)))) { timer.Handle(); }
        Assert.Empty(schedule.Working);
        var sent = h.Client.Commands.OfType<SubmitOrder>().ToList();
        Assert.Equal(expected, sent.Count);
        foreach (var item in sent)
        {
            var child = item.Order;
            Assert.Equal(parent.ClientOrderId, child.ExecSpawnId);
            Assert.Equal(1m, child.Quantity.Value);
        }
    }
}
