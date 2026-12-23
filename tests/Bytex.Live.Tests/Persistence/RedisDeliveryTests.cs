using Bytex.Core.Messaging;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Identifiers;
using Bytex.Live.Tests.Support;
using Bytex.Persistence.Redis;

namespace Bytex.Live.Tests.Persistence;

public sealed class RedisDeliveryTests
{
    private static readonly ModuleHostId Owner = new("TESTER-001");
    private static readonly RedisBusStreamConfig Config = new() { ModuleHostId = Owner.Value, Topics = ["events"] };

    [Fact]
    public async Task Configured_groups_capture_real_topics_once_and_ignore_similar_names()
    {
        MessageBus bus = new(Owner);
        MemoryRedisStore store = new();
        RedisBusStream stream = new(Config with { Topics = ["data.quotes", "events.order", "data.quotes"] }, bus, store);
        bus.Publish(Topics.Quotes(MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT")), "quote");
        bus.Publish(Topics.OrderEvents(new StrategyId("Test-001")), "order");
        bus.Publish("events.orders.other", "excluded");
        bus.Publish("data.quotesExtra", "excluded");
        await stream.DisposeAsync();
        Assert.Equal(2, stream.Published);
        Assert.Single(store.Streams["bytex:TESTER-001:stream:data.quotes"]);
        Assert.Single(store.Streams["bytex:TESTER-001:stream:events.order"]);
        Assert.Empty(bus.Topics);
    }

    [Fact]
    public void Invalid_topics_leave_no_partial_subscription()
    {
        MessageBus bus = new(Owner);
        Assert.Throws<ArgumentException>(() => new RedisBusStream(Config with { Topics = ["events", " "] }, bus, new MemoryRedisStore()));
        Assert.Empty(bus.Topics);
    }

    [Fact]
    public async Task Redis_counts_undeliverable_JSON_messages_before_queueing_and_keeps_the_next_message()
    {
        List<Exception> errors = [];
        MessageBus bus = new(Owner, onHandlerError: (error, _, _) => errors.Add(error));
        MemoryRedisStore store = new();
        RedisBusStream stream = new(Config, bus, store);

        bus.Publish("events", new { Signal = double.NaN });
        bus.Publish("events", new { Details = default(System.Text.Json.JsonElement) });
        bus.Publish("events", "next");
        await stream.DisposeAsync();

        Assert.Equal(2, stream.Dropped);
        Assert.Equal(1, stream.Published);
        Assert.Empty(errors);
        Assert.Equal("\"next\""u8.ToArray(), Assert.Single(store.Streams["bytex:TESTER-001:stream:events"])["payload"]);
    }

    [Fact]
    public async Task A_cancelled_write_counts_one_drop_and_does_not_stop_the_writer()
    {
        int count = 0;
        MemoryRedisStore store = new() { BeforeStreamAdd = () => { if (++count == 1) { throw new TaskCanceledException(); } } };
        MessageBus bus = new(Owner);
        RedisBusStream stream = new(Config, bus, store);
        bus.Publish("events", "first");
        bus.Publish("events", "second");
        await stream.DisposeAsync();
        Assert.Equal(1, stream.Published);
        Assert.Equal(1, stream.Dropped);
        Assert.Equal("\"second\""u8.ToArray(), Assert.Single(store.Streams["bytex:TESTER-001:stream:events"])["payload"]);
    }

    [Fact]
    public async Task Disposal_skips_a_subscription_that_has_not_entered_its_callback()
    {
        List<Exception> errors = [];
        MessageBus bus = new(Owner, onHandlerError: (error, _, _) => errors.Add(error));
        RedisBusStream stream = new(Config, bus, new MemoryRedisStore());
        Task? shutdown = null;
        bus.Subscribe("events", _ => shutdown = stream.DisposeAsync().AsTask(), priority: 1);
        bus.Publish("events", "late");
        await shutdown!;
        await stream.DisposeAsync();
        Assert.Empty(errors);
        Assert.Equal(0, stream.Dropped);
        Assert.Equal(0, stream.Published);
    }

    private sealed class DuringSerialization(Action onRead)
    {
        public int Value
        {
            get
            {
                onRead();
                return 1;
            }
        }
    }

    [Fact]
    public async Task A_callback_already_in_dispatch_survives_disposal()
    {
        List<Exception> errors = [];
        MessageBus bus = new(Owner, onHandlerError: (error, _, _) => errors.Add(error));
        RedisBusStream stream = new(Config, bus, new MemoryRedisStore());
        Task? shutdown = null;
        // The property is read inside Enqueue, after dispatch but before TryWrite.
        bus.Publish("events", new DuringSerialization(() => shutdown = stream.DisposeAsync().AsTask()));
        Assert.NotNull(shutdown);
        await shutdown;
        await stream.DisposeAsync();
        Assert.Empty(errors);
        Assert.Empty(bus.Topics);
        Assert.Equal(1, stream.Dropped);
        Assert.Equal(0, stream.Published);
    }

    [Fact]
    public async Task Shutdown_drains_once_and_accounts_for_every_queued_or_evicted_message()
    {
        using ManualResetEventSlim writing = new();
        using ManualResetEventSlim release = new();
        MemoryRedisStore store = new() { BeforeStreamAdd = () => { writing.Set(); release.Wait(TimeSpan.FromSeconds(10)); } };
        MessageBus bus = new(Owner);
        RedisBusStream stream = new(Config with { QueueCapacity = 1 }, bus, store);
        bus.Publish("events", "first");
        try
        {
            Assert.True(writing.Wait(TimeSpan.FromSeconds(5)));
            for (int i = 0; i < 50; i++) { bus.Publish("events", i); }
            Task first = stream.DisposeAsync().AsTask();
            Task again = stream.DisposeAsync().AsTask();
            Assert.False(first.IsCompleted);
            Assert.False(again.IsCompleted);
            release.Set();
            await Task.WhenAll(first, again);
            Assert.Equal(2, stream.Published);
            Assert.Equal(49, stream.Dropped);
            Assert.Equal("49"u8.ToArray(), store.Streams["bytex:TESTER-001:stream:events"][1]["payload"]);
            Assert.Empty(bus.Topics);
        }
        finally
        {
            release.Set();
            await stream.DisposeAsync();
        }
    }
}
