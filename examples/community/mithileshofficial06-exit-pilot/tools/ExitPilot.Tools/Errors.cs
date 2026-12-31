using Microsoft.Extensions.Logging;

namespace ExitPilot.Tools;

/// <summary>Keeps the errors that Bytex logs during a run, so that a run that stopped can say why.</summary>
internal sealed class Errors : ILoggerFactory, ILogger
{
    private readonly List<string> _messages = [];

    public string Text => string.Join(Environment.NewLine, _messages);

    public ILogger CreateLogger(string categoryName) => this;

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (IsEnabled(logLevel))
        {
            _messages.Add($"{formatter(state, exception)} {exception}");
        }
    }

    public void Dispose()
    {
    }
}
