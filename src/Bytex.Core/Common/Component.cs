using Bytex.Core.Messaging;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Timing;
using Microsoft.Extensions.Logging;

namespace Bytex.Core.Common;

public sealed class InvalidStateTransitionException : InvalidOperationException
{
    public InvalidStateTransitionException(ComponentId id, ComponentState from, string trigger)
        : base($"Component {id}: cannot {trigger} from state {from}.")
    {
    }
}

public interface IComponent
{
    ComponentId Id { get; }

    ComponentState State { get; }

    bool IsRunning { get; }

    void Start();

    void Stop();

    void Resume();

    void Reset();

    void Dispose();

    void Degrade();

    void Fault();

    event Action<ComponentStateChanged>? StateChanged;
}

/// <summary>
/// Base class providing the uniform lifecycle state machine for engines, clients, runtimeModules, and strategies.
/// </summary>
public abstract class Component : IComponent
{
    private IClock? _clock;
    private ILogger? _logger;

    protected Component(ComponentId id)
    {
        Id = id;
        State = ComponentState.PreInitialized;
    }

    public ComponentId Id { get; protected set; }

    public ComponentState State { get; private set; }

    public bool IsInitialized => State != ComponentState.PreInitialized;

    public bool IsRunning => State == ComponentState.Running;

    public bool IsStopped => State == ComponentState.Stopped;

    public bool IsDisposed => State == ComponentState.Disposed;

    public bool IsDegraded => State == ComponentState.Degraded;

    public bool IsFaulted => State == ComponentState.Faulted;

    public event Action<ComponentStateChanged>? StateChanged;

    /// <summary>
    /// Clock supplied by the owning tradingRuntime when the component is registered.
    /// </summary>
    protected IClock Clock => _clock ?? throw new InvalidOperationException($"Component {Id} has not been registered with a tradingRuntime.");

    protected ILogger Log => _logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    protected bool HasClock => _clock is not null;

    /// <summary>
    /// Called by the tradingRuntime to provide clock and logging before the component is used.
    /// </summary>
    public virtual void Initialize(IClock clock, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _clock = clock;
        _logger = loggerFactory.CreateLogger(GetType().FullName ?? GetType().Name);
        if (State == ComponentState.PreInitialized)
        {
            Transition(ComponentState.Ready);
        }
    }

    protected void SetReady()
    {
        if (State == ComponentState.PreInitialized)
        {
            Transition(ComponentState.Ready);
        }
    }

    public void Start()
    {
        Require("start", ComponentState.Ready, ComponentState.Stopped);
        Transition(ComponentState.Starting);
        try
        {
            OnStart();
        }
        catch (Exception e)
        {
            Log.LogError(e, "Component {Id} failed to start", Id);
            Transition(ComponentState.Faulting);
            Transition(ComponentState.Faulted);
            throw;
        }

        CompleteStart(ComponentState.Starting);
    }

    private void CompleteStart(ComponentState expected)
    {
        if (State == expected)
        {
            Transition(ComponentState.Running);
            if (IsRunning)
            {
                OnRunning();
            }
        }
    }

    public void Stop()
    {
        Require("stop", ComponentState.Running, ComponentState.Degraded);
        Transition(ComponentState.Stopping);
        try
        {
            StopOwnedState();
            OnStop();
        }
        catch (Exception e)
        {
            Log.LogError(e, "Component {Id} failed to stop", Id);
            Transition(ComponentState.Faulting);
            Transition(ComponentState.Faulted);
            throw;
        }

        if (State == ComponentState.Stopping)
        {
            Transition(ComponentState.Stopped);
        }
    }

    public void Resume()
    {
        Require("resume", ComponentState.Stopped, ComponentState.Degraded);
        Transition(ComponentState.Resuming);
        InvokeTransitionHook(OnResume);
        CompleteStart(ComponentState.Resuming);
    }

    public void Reset()
    {
        Require("reset", ComponentState.Ready, ComponentState.Stopped);
        Transition(ComponentState.Resetting);
        InvokeTransitionHook(() =>
        {
            ResetOwnedState();
            OnReset();
        });
        if (State == ComponentState.Resetting)
        {
            Transition(ComponentState.Ready);
        }
    }

    public void Dispose()
    {
        if (State == ComponentState.Disposed)
        {
            return;
        }

        if (State is ComponentState.Running or ComponentState.Degraded)
        {
            try { Stop(); }
            catch (Exception stopFailure)
            {
                try { DisposeStopped(); }
                catch (Exception cleanupFailure) { throw new AggregateException(stopFailure, cleanupFailure); }
                throw;
            }
        }
        DisposeStopped();
    }

    private void DisposeStopped()
    {
        Require("dispose", ComponentState.PreInitialized, ComponentState.Ready, ComponentState.Stopped, ComponentState.Faulted);
        Transition(ComponentState.Disposing);
        try
        {
            OnDispose();
        }
        finally
        {
            if (_registrations is not null)
            {
                foreach (var registration in _registrations)
                {
                    if (registration.Bus is MessageBus concrete)
                    {
                        concrete.DeregisterIfCurrent(registration.Key, registration.Handler);
                    }
                    else
                    {
                        registration.Bus.Deregister(registration.Key);
                    }
                }

                _registrations.Clear();
            }

            DisposeOwnedState();
            Transition(ComponentState.Disposed);
        }

        GC.SuppressFinalize(this);
    }

    public void Degrade()
    {
        Require("degrade", ComponentState.Running);
        Transition(ComponentState.Degrading);
        InvokeTransitionHook(OnDegrade);
        if (State == ComponentState.Degrading)
        {
            Transition(ComponentState.Degraded);
        }
    }

    public void Fault()
    {
        if (State is ComponentState.Faulted or ComponentState.Disposed)
        {
            return;
        }

        Transition(ComponentState.Faulting);
        try
        {
            OnFault();
        }
        finally
        {
            Transition(ComponentState.Faulted);
        }
    }

    private void InvokeTransitionHook(Action hook)
    {
        try
        {
            hook();
        }
        catch (Exception e)
        {
            Log.LogError(e, "Component {Id} failed while {State}", Id, State);
            Transition(ComponentState.Faulting);
            Transition(ComponentState.Faulted);
            throw;
        }
    }

    internal virtual void OnRunning()
    {
    }

    protected virtual void OnStart()
    {
    }

    internal virtual void StopOwnedState()
    {
    }

    protected virtual void OnStop()
    {
    }

    protected virtual void OnResume()
    {
    }

    // Framework-owned state must reset even when user code overrides OnReset without calling base.
    internal virtual void ResetOwnedState()
    {
    }

    protected virtual void OnReset()
    {
    }

    private List<(IMessageBus Bus, string Key, Action<object> Handler)>? _registrations;

    internal void RegisterEndpoint(IMessageBus bus, string key, Action<object> handler)
    {
        bus.Register(key, handler);
        (_registrations ??= []).Add((bus, key, handler));
    }

    internal virtual void DisposeOwnedState()
    {
    }

    protected virtual void OnDispose()
    {
    }

    protected virtual void OnDegrade()
    {
    }

    protected virtual void OnFault()
    {
    }

    private void Require(string trigger, params ComponentState[] allowed)
    {
        if (Array.IndexOf(allowed, State) < 0)
        {
            throw new InvalidStateTransitionException(Id, State, trigger);
        }
    }

    private void Transition(ComponentState next)
    {
        ComponentState previous = State;
        State = next;
        if (StateChanged is { } handler)
        {
            Model.Primitives.UnixNanos now = _clock?.Timestamp ?? Model.Primitives.UnixNanos.FromDateTimeOffset(DateTimeOffset.UtcNow);
            handler(new ComponentStateChanged(Id, previous, next, Guid.NewGuid(), now, now));
        }
    }

    public override string ToString() => $"{GetType().Name}({Id}, {State})";
}
