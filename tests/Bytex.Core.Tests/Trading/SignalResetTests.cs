using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Tests.Support;
using Bytex.Core.Trading;

namespace Bytex.Core.Tests.Trading;

public sealed class SignalResetTests
{
    private sealed class Publisher() : Strategy(new StrategyConfig { StrategyId = new StrategyId("P-001") })
    {
        public void Raise() => PublishSignal("risk-off", 1m);
    }

    private sealed class Listener() : Strategy(new StrategyConfig { StrategyId = new StrategyId("L-002") })
    {
        public int Heard { get; private set; }

        public void Listen() => SubscribeSignal("risk-off");

        protected override void OnSignal(Signal signal) => Heard++;

        protected override void OnReset() => Heard = 0;
    }

    private sealed class RegisteredListener() : Strategy(new StrategyConfig { StrategyId = new StrategyId("R-003") })
    {
        public int Heard { get; private set; }

        protected override void OnRegistered() => SubscribeSignal("risk-off");

        protected override void OnSignal(Signal signal) => Heard++;
    }

    [Fact]
    public void ASignalSubscriptionMadeAtRegistrationSurvivesReset()
    {
        using TradingRuntimeHarness h = new();
        Publisher publisher = new();
        RegisteredListener listener = new();
        h.TradingRuntime.ModuleHost.AddStrategy(publisher);
        h.TradingRuntime.ModuleHost.AddStrategy(listener);
        h.TradingRuntime.Start();
        h.TradingRuntime.Reset();
        h.TradingRuntime.Start();

        publisher.Raise();

        Assert.Equal(1, listener.Heard);
    }

    [Fact]
    public void ASignalSubscriptionFromOneRunIsNotThereInTheNext()
    {
        using TradingRuntimeHarness h = new();
        Publisher publisher = new();
        Listener listener = new();
        h.TradingRuntime.ModuleHost.AddStrategy(publisher);
        h.TradingRuntime.ModuleHost.AddStrategy(listener);
        h.TradingRuntime.Start();
        listener.Listen();
        publisher.Raise();
        Assert.Equal(1, listener.Heard);

        h.TradingRuntime.Reset();
        h.TradingRuntime.Start();
        publisher.Raise();

        // The second run has not subscribed yet, so it hears nothing, as the first run did before it subscribed.
        Assert.Equal(0, listener.Heard);
        listener.Listen();
        publisher.Raise();
        Assert.Equal(1, listener.Heard);
    }
}
