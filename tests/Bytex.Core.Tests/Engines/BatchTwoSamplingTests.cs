using Bytex.Core.Adapters;
using Bytex.Core.Caching;
using Bytex.Core.Engines;
using Bytex.Core.Messaging;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Model;
using Bytex.Core.Tests.Support;
using Bytex.Core.Timing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Core.Tests.Engines;

public sealed class BatchTwoSamplingTests
{
    private static UnixNanos Minute(int value) => UnixNanos.FromSeconds(60L * value);
    private static CandleSeries Series(SamplingMethod method, int step = 1, CandleOrigin origin = CandleOrigin.Computed) =>
        new(TestIds.BtcUsdt, new SamplingRule(step, method, PriceType.Last), origin);

    private static TradeTick Trade(int minute, decimal price, decimal size) =>
        new(TestIds.BtcUsdt, new Price(price, 4), new Quantity(size, 4), AggressorSide.Buyer,
            new TradeId($"t-{minute}"), Minute(minute), Minute(minute));

    private static Bar Provider(int minute, SamplingMethod method = SamplingMethod.Minute)
    {
        Price p = new(100 + minute, 2);
        return new Bar(Series(method, origin: CandleOrigin.Provider), p, p, p, p, Quantity.Parse("1"), Minute(minute), Minute(minute));
    }

    private sealed class Service
    {
        public TestClock Clock { get; } = new();
        public MessageBus Bus { get; } = new(TestIds.ModuleHost);
        public Cache Cache { get; } = new();
        public MarketDataService Data { get; }
        public Service(MarketDataServiceConfig? config = null)
        {
            Data = new MarketDataService(Bus, Cache, config);
            Data.Initialize(Clock, NullLoggerFactory.Instance);
            Data.ProcessInstrument(TestInstruments.BtcUsdt());
        }
        public void Subscribe(CandleSeries series) => Data.Execute(new SubscribeBars(series, null, Guid.NewGuid(), default));
    }

    [Fact]
    public void Issue3807_ValueThresholdsUseTheContractFaceAndPriceConvention()
    {
        foreach (bool inverse in new[] { false, true })
        {
            var spec = ModelFixtures.BtcUsdtSpec() with { Multiplier = Quantity.Parse("8"), IsInverse = inverse };
            var instrument = new CurrencyPair(spec);
            int threshold = inverse ? 4 : 64;
            foreach (var method in new[] { SamplingMethod.Value, SamplingMethod.ValueImbalance, SamplingMethod.ValueRuns })
            {
                List<Bar> bars = [];
                var series = Series(method, threshold);
                BarAggregator aggregator = method switch
                {
                    SamplingMethod.Value => new ValueBarAggregator(instrument, series, bars.Add, new TestClock()),
                    SamplingMethod.ValueImbalance => new ImbalanceBarAggregator(instrument, series, bars.Add, new TestClock()),
                    _ => new RunsBarAggregator(instrument, series, bars.Add, new TestClock()),
                };
                aggregator.HandleTradeTick(Trade(1, 4m, 1m));
                Assert.Empty(bars);
                aggregator.HandleTradeTick(Trade(2, 4m, 1m));
                Assert.Equal(2m, Assert.Single(bars).Volume.Value);
            }
        }
    }

    [Fact]
    public void Issue4527_NonTimeInputCannotInterruptAFinerTimeBarStream()
    {
        TestClock clock = new();
        List<Bar> bars = [];
        TimeBarAggregator time = new(TestInstruments.BtcUsdt(), Series(SamplingMethod.Minute, 2), bars.Add, clock);
        time.Start();
        time.HandleBar(Provider(1, SamplingMethod.Volume));
        time.HandleBar(Provider(1));
        clock.AdvanceAndRun(Minute(2));
        time.HandleBar(Provider(2));
        Assert.Equal(2m, Assert.Single(bars).Volume.Value);
    }

    [Fact]
    public void Issue5523_GapBeforeTheClosingProviderBarDoesNotPublishEarly()
    {
        TestClock clock = new();
        List<Bar> bars = [];
        TimeBarAggregator time = new(TestInstruments.BtcUsdt(), Series(SamplingMethod.Minute, 5), bars.Add, clock);
        time.Start();
        foreach (int minute in new[] { 1, 2, 3 }) { time.HandleBar(Provider(minute)); }
        clock.AdvanceAndRun(Minute(5));
        Assert.Empty(bars);
        time.HandleBar(Provider(5));
        Assert.Equal((105m, 4m), (Assert.Single(bars).Close.Value, bars[0].Volume.Value));
    }

    [Fact]
    public void Issue5762_CompleteFirstProviderWindowCanPrecedeClockRegistration()
    {
        foreach (bool full in new[] { true, false })
        {
            TestClock clock = new(Minute(1));
            List<Bar> bars = [];
            TimeBarAggregator time = new(TestInstruments.BtcUsdt(), Series(SamplingMethod.Minute, 5), bars.Add, clock);
            time.Start();
            for (int minute = full ? 1 : 2; minute <= 5; minute++)
            {
                clock.AdvanceAndRun(Minute(minute));
                time.HandleBar(Provider(minute));
            }
            if (full) { Assert.Equal(5m, Assert.Single(bars).Volume.Value); }
            else { Assert.Empty(bars); }
        }
    }

    [Fact]
    public void Issue6018_BoundaryTradeStartsTheNextBarWhileTheProviderCloseIsPending()
    {
        TestClock clock = new();
        List<Bar> bars = [];
        TimeBarAggregator time = new(TestInstruments.BtcUsdt(), Series(SamplingMethod.Minute, 2), bars.Add, clock);
        time.Start();
        time.HandleBar(Provider(1));
        clock.AdvanceAndRun(Minute(2));
        time.HandleTradeTick(Trade(2, 40m, 3m));
        time.HandleBar(Provider(2));
        time.HandleTradeTick(Trade(3, 42m, 5m));
        clock.AdvanceAndRun(Minute(4));
        Assert.Equal(2, bars.Count);
        Assert.Equal((102m, 2m), (bars[0].Close.Value, bars[0].Volume.Value));
        Assert.Equal((40m, 42m, 8m), (bars[1].Open.Value, bars[1].Close.Value, bars[1].Volume.Value));
    }

    [Fact]
    public void Issue5836_InstrumentRefreshChangesPrecisionOfActiveBars()
    {
        Service service = new();
        CandleSeries series = Series(SamplingMethod.Tick);
        service.Subscribe(series);
        service.Data.Process(Trade(1, 20m, 2m));
        var spec = ModelFixtures.BtcUsdtSpec() with { PricePrecision = 4, SizePrecision = 4,
            PriceIncrement = Price.Parse(".0001"), SizeIncrement = Quantity.Parse(".0001") };
        service.Data.ProcessInstrument(new CurrencyPair(spec));
        service.Data.Process(Trade(2, 20.0134m, 2.0034m));
        Bar last = service.Cache.Bars(series)[0];
        Assert.Equal((20.0134m, 2.0034m), (last.Close.Value, last.Volume.Value));
    }

    [Theory]
    [InlineData(SamplingMethod.Volume, 1)]
    [InlineData(SamplingMethod.Value, 50000)]
    public void Unsubscribing_inside_the_first_split_bar_stops_the_old_feed_at_that_close(SamplingMethod method, int step)
    {
        Service service = new();
        var series = Series(method, step);
        service.Data.Start();
        service.Subscribe(series);
        List<Bar> closes = [];
        service.Bus.Subscribe(Topics.Bars(series), message =>
        {
            closes.Add((Bar)message);
            if (closes.Count == 1)
            {
                service.Data.Execute(new UnsubscribeBars(series, null, Guid.NewGuid(), service.Clock.Timestamp));
                service.Subscribe(series);
            }
        });

        // The first close replaces the subscription while the trade still has 1.5 BTC left.
        service.Data.Process(Trade(1, 50000m, 2.5m));
        Assert.Equal(Minute(1), Assert.Single(closes).EventTime);
        service.Data.Process(Trade(2, 50000m, 0.5m));
        Assert.Single(closes);
        service.Data.Process(Trade(3, 50000m, 0.5m));
        Assert.Equal([Minute(1), Minute(3)], closes.Select(b => b.EventTime));
        Assert.All(closes, bar => Assert.Equal(1m, bar.Volume.Value));
    }

    [Fact]
    public void Issue5902_StopDropsPartialBuildersAndThresholdProgressAcrossSamplingKinds()
    {
        foreach (var method in new[] { SamplingMethod.Tick, SamplingMethod.Volume, SamplingMethod.Value,
            SamplingMethod.TickImbalance, SamplingMethod.VolumeImbalance, SamplingMethod.ValueImbalance,
            SamplingMethod.TickRuns, SamplingMethod.VolumeRuns, SamplingMethod.ValueRuns })
        {
            Service service = new();
            var series = Series(method, 2);
            service.Data.Start();
            service.Subscribe(series);
            service.Data.Process(Trade(1, 1m, 1m));
            service.Data.Stop();
            service.Data.Start();
            service.Data.Process(Trade(2, 1m, 1m));
            Assert.Empty(service.Cache.Bars(series));
            service.Data.Process(Trade(3, 1m, 1m));
            Assert.Equal(2m, Assert.Single(service.Cache.Bars(series)).Volume.Value);
        }
    }

    [Fact]
    public void Issue4375_StaleBookAndStatusInputsAreNeitherAppliedNorPublished()
    {
        Service service = new(new MarketDataServiceConfig { ValidateDataSequence = true });
        var id = TestIds.BtcUsdt;
        List<object> messages = [];
        foreach (string topic in new[] { Topics.BookDeltas(id), Topics.BookSnapshots(id), Topics.Status(id) })
        {
            service.Bus.Subscribe(topic, messages.Add);
        }
        OrderBookDelta Delta(int minute, decimal price) => new(id, BookAction.Add,
            new BookOrder(OrderSide.Buy, new Price(price, 2), Quantity.Parse("1"), 0), RecordFlags.Last, 1, Minute(minute), Minute(minute));
        OrderBookDeltas Batch(int minute, decimal price) => new(id, [Delta(minute, price)], RecordFlags.Last, 2, Minute(minute), Minute(minute));
        OrderBookDepth Depth(int minute, decimal price) => new(id, [new(new Price(price, 2), Quantity.Parse("2"), 1)], [],
            RecordFlags.Snapshot, 3, Minute(minute), Minute(minute));
        service.Data.Process(Delta(3, 11)); service.Data.Process(Delta(1, 99));
        service.Data.Process(Batch(4, 12)); service.Data.Process(Batch(2, 99));
        service.Data.Process(Depth(5, 15)); service.Data.Process(Depth(1, 99));
        service.Data.Process(new InstrumentStatus(id, MarketStatus.Open, null, Minute(5), Minute(5)));
        service.Data.Process(new InstrumentStatus(id, MarketStatus.Halted, null, Minute(1), Minute(1)));
        Assert.Equal(4, messages.Count);
        Assert.Equal(15m, service.Cache.OrderBook(id)?.BestBidPrice?.Value);
        Assert.Equal(MarketStatus.Open, Assert.IsType<InstrumentStatus>(messages[^1]).Status);
    }

    [Fact]
    public void Issue4744_SnapshotSetupFailureLeavesNoReferenceOrTimer()
    {
        Service service = new();
        var id = TestIds.BtcUsdt;
        var command = new SubscribeOrderBookSnapshots(id, BookType.L2, 5, TimeSpan.Zero, null, Guid.NewGuid(), default);
        Assert.ThrowsAny<ArgumentException>(() => service.Data.Execute(command));
        Assert.DoesNotContain(command.Topic, service.Data.SubscribedTopics);
        service.Data.Execute(command with { Interval = TimeSpan.FromSeconds(1) });
        Assert.Equal(1, service.Clock.TimerCount);
        service.Data.Execute(new UnsubscribeOrderBookSnapshots(id, null, Guid.NewGuid(), default));
        Assert.Equal(0, service.Clock.TimerCount);
        Assert.Empty(service.Data.SubscribedTopics);
    }

    private sealed class SometimesFails(TradingRuntimeServices services)
        : DataClientBase(new ClientId("test"), TestIds.Binance, services)
    {
        public int Attempts { get; private set; }
        public bool Reject { get; set; }
        private Task Call()
        {
            Attempts++;
            if (Reject) { throw new InvalidOperationException("temporary local failure"); }
            return Task.CompletedTask;
        }
        public override Task SubscribeAsync(SubscribeCommand command, CancellationToken ct) => Call();
        public override Task UnsubscribeAsync(UnsubscribeCommand command, CancellationToken ct) => Call();
    }

    [Fact]
    public void Issue5146_SynchronousClientFailuresUseTheDispatchFailurePath()
    {
        Service service = new();
        var client = new SometimesFails(new TradingRuntimeServices(service.Clock, service.Cache, service.Bus,
            NullLoggerFactory.Instance, TestIds.ModuleHost, TradingEnvironment.Backtest)) { Reject = true };
        service.Data.RegisterClient(client);
        var command = new SubscribeTradeTicks(TestIds.BtcUsdt, null, Guid.NewGuid(), default);
        service.Data.Execute(command);
        service.Data.Resubscribe(client);
        service.Data.Execute(new UnsubscribeTradeTicks(TestIds.BtcUsdt, null, Guid.NewGuid(), default));
        client.Reject = false;
        service.Data.Execute(command);
        Assert.Equal(4, client.Attempts);
        Assert.Contains(command.Topic, service.Data.SubscribedTopics);
    }
}
