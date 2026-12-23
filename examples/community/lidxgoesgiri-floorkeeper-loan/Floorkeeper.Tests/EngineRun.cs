using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Floorkeeper.Strategies;
using Microsoft.Extensions.Logging;

namespace Floorkeeper.Tests;

/// <summary>Runs a backtest file the way the command line does: the same reader, the same plugin, the same node.</summary>
internal sealed class EngineRun : ILoggerFactory, ILogger
{
    private readonly List<string> _errors = [];

    /// <summary>What the run logged as an error.</summary>
    public IReadOnlyList<string> Errors => _errors;

    public Task<BacktestResult> RunAsync(string json)
    {
        PluginRegistry registry = new();
        registry.AddPlugin(new FloorkeeperPlugin());
        return new BacktestNode(registry, this).RunAsync(JsonSerializer.Deserialize<BacktestRunConfig>(json, BytexJson.Strict)!);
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
}
