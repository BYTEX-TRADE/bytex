using System.Reflection;
using System.Text.Json;
using Bytex.Core.Messaging;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Tests.Support;
using Bytex.Core.Timing;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Core.Tests.Plugins;

public sealed class BatchThreeRuntime
{
    private sealed class OpenPlugin<T> : IPlugin
    {
        public string Id => "open";
        public string Version => "1";
        public void Register(IPluginRegistry registry) { }
    }

    private sealed class MixedAssembly : Assembly
    {
        public override Type[] GetTypes() => [typeof(OpenPlugin<>), typeof(SamplePlugin)];
    }

    [Fact]
    public void Issue4353_UnboundPluginDoesNotBlockUsablePlugin()
    {
        var plugins = PluginLoader.FindPlugins(new MixedAssembly());
        Assert.IsType<SamplePlugin>(Assert.Single(plugins));
    }

    public sealed class DefaultStrategy : Strategy { }

    [Fact]
    public void Issue4551_DefaultConstructorCannotDiscardScalarOrArraySettings()
    {
        var provider = new ImportableStrategyProvider();
        StrategyDefinition Definition(string json) => new(provider.Id, typeof(DefaultStrategy).AssemblyQualifiedName!,
            JsonSerializer.Deserialize<JsonElement>(json));
        foreach (var json in new[] { "42", "false", "[]", "[1,2]", "\"abc\"" })
        {
            Assert.Throws<JsonException>(() => provider.Create(Definition(json)));
        }

        Assert.IsType<DefaultStrategy>(provider.Create(Definition("{}")));
        Assert.IsType<DefaultStrategy>(provider.Create(Definition("null")));
    }

    [Fact]
    public void Issue4739_RecoveryCountsOnlyMissedPeriodsThroughStop()
    {
        using var clock = new LiveClock();
        var interval = TimeSpan.FromMinutes(1);
        long step = interval.Ticks * UnixNanos.NanosPerTick;
        clock.Resume(new Dictionary<string, TimerSchedule>
        {
            ["ended"] = new(step, step), ["never"] = new(7 * step, step),
        });
        var stop = new UnixNanos(step * 4);
        clock.SetTimer("ended", interval, stop: stop);
        clock.SetTimer("never", interval, stop: stop);
        Assert.Empty(clock.TimerNames);
        Assert.Equal(4, clock.Missed);
    }

    [Fact]
    public void Issue5149_WildcardsSpanLineBreaksAndMatchToAbsoluteEnd()
    {
        var bus = new MessageBus(TestIds.ModuleHost);
        List<object> deliveries = [];
        bus.Subscribe("quote.*.bid", deliveries.Add);
        bus.Subscribe("trade.?.last", deliveries.Add);
        bus.Publish("quote.BTC.bid", 1);
        bus.Publish("quote.BTC.bid\n", 2);
        bus.Publish("quote.A\nB.bid", 3);
        bus.Publish("trade.\n.last", 4);
        Assert.Equal(new object[] { 1, 3, 4 }, deliveries);
    }

    [Fact]
    public void Issue5292_EmptyLocalTimerNamesAreRejectedBeforeScoping()
    {
        var h = new RiskHarness();
        var module = new ProbeRuntimeModule();
        module.Register(TestIds.ModuleHost, h.Clock, h.Cache, h.Bus, h.Portfolio, NullLoggerFactory.Instance);
        module.Start();
        var interval = TimeSpan.FromSeconds(15);
        Assert.Throws<ArgumentException>(() => module.DoSetTimer(" ", interval));
        Assert.Throws<ArgumentException>(() => module.DoSetTimeAlert("", h.Clock.Timestamp + interval));
        Assert.Empty(h.Clock.TimerNames);
        module.DoSetTimer("normal", interval);
        Assert.EndsWith(":normal", Assert.Single(h.Clock.TimerNames), StringComparison.Ordinal);
    }
}
