using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;
using Floorkeeper.Strategies;
using Microsoft.Extensions.Logging;

namespace Floorkeeper.Tests;

/// <summary>Runs a backtest file the way the command line does: the same reader, the same plugin, the same node.</summary>
internal sealed class EngineRun : ILoggerFactory, ILogger
{
    private readonly List<string> _errors = [];

    /// <summary>What the run logged as an error.</summary>
    public IReadOnlyList<string> Errors => _errors;

    public Task<BacktestResult> RunAsync(string json) => Node().RunAsync(Read(json));

    /// <summary>
    /// The same run, but after the bar that closes at <paramref name="restart"/> a new copy of the strategy takes over, as in a node that
    /// was stopped and started again. The account, the orders and the positions are still there; what the strategy remembers comes back
    /// only when <paramref name="keepState"/> is true. For runs that leave their positions open at the end.
    /// </summary>
    public async Task<BacktestResult> RunWithRestartAsync(string json, UnixNanos restart, bool keepState = true)
    {
        using BacktestEngine engine = await Node().BuildEngineAsync(Read(json));
        engine.Run(end: restart, streaming: true);
        Restart(engine, keepState);
        engine.Run(streaming: true);
        engine.End();
        return engine.GetResult();
    }

    /// <summary>
    /// The same run, but the Engine refuses every order after the bar of <paramref name="from"/>, up to that of <paramref name="to"/>. Then
    /// it goes on, with a new copy of the strategy if <paramref name="thenRestart"/> is true.
    /// </summary>
    public async Task<BacktestResult> RunWithHaltAsync(string json, UnixNanos from, UnixNanos to, bool thenRestart)
    {
        using BacktestEngine engine = await Node().BuildEngineAsync(Read(json));
        engine.Run(end: from, streaming: true);
        engine.TradingRuntime.OrderPolicy.SetTradingState(TradingState.Halted);
        engine.Run(end: to, streaming: true);
        engine.TradingRuntime.OrderPolicy.SetTradingState(TradingState.Active);
        if (thenRestart)
        {
            Restart(engine, keepState: true);
        }

        engine.Run(streaming: true);
        engine.End();
        return engine.GetResult();
    }

    public ILogger CreateLogger(string categoryName) => this;

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public void Dispose()
    {
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (IsEnabled(logLevel))
        {
            _errors.Add($"{formatter(state, exception)} {exception?.Message}".TrimEnd());
        }
    }

    private static void Restart(BacktestEngine engine, bool keepState)
    {
        Strategy stopped = Assert.Single(engine.ModuleHost.Strategies);
        stopped.Stop();
        stopped.Save();
        engine.ModuleHost.RemoveStrategy(stopped.StrategyId);

        Strategy started = (Strategy)Activator.CreateInstance(stopped.GetType(), stopped.Config)!;
        engine.ModuleHost.AddStrategy(started);
        if (keepState)
        {
            // A node that keeps its state on disk loads it twice: from the disk, and again when the strategies start.
            started.Load();
            started.Load();
        }

        started.Start();
    }

    private static BacktestRunConfig Read(string json) => JsonSerializer.Deserialize<BacktestRunConfig>(json, BytexJson.Strict)!;

    private BacktestNode Node()
    {
        PluginRegistry registry = new();
        registry.AddPlugin(new FloorkeeperPlugin());
        return new BacktestNode(registry, this);
    }
}
