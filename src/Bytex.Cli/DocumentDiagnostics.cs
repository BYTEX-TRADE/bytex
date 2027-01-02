using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Documents;
using Bytex.Documents.Runtime;

namespace Bytex.Cli;

/// <summary>Capture the same strategy instance that the node runs, including its bounded decision history.</summary>
internal sealed class DocumentDiagnostics(IStrategyProvider provider, string output) : IStrategyProvider
{
    private DocumentStrategy? _strategy;

    // A stopped strategy may still have produced a report. It must not be ranked as a successful zero-trade run.
    internal static string? MemberFailure(string? failure, IReadOnlyList<string>? faulted) =>
        failure ?? (faulted is { Count: > 0 } ? $"Strategies that faulted: {string.Join(", ", faulted)}" : null);

    public static DocumentDiagnostics Attach(PluginRegistry registry, IReadOnlyList<BacktestRunConfig> runs)
    {
        if (runs is not [{ Strategies: [{ ProviderId: DocumentStrategyProvider.ProviderId }], OutputDirectory: { } path }]
            || string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("--document-diagnostics requires one document strategy and an output directory.");
        }

        if (!registry.StrategyProviders.TryGetValue(DocumentStrategyProvider.ProviderId, out var documentProvider))
        {
            throw new InvalidOperationException($"Missing strategy provider '{DocumentStrategyProvider.ProviderId}' for document diagnostics.");
        }
        var capture = new DocumentDiagnostics(documentProvider, path);
        registry.AddStrategyProvider(capture);
        return capture;
    }

    public string Id => provider.Id;
    public IReadOnlyList<StrategyDescriptor> Describe() => provider.Describe();
    public ValidationResult Validate(StrategyDefinition definition) => provider.Validate(definition);

    public Strategy Create(StrategyDefinition definition)
    {
        _strategy = (DocumentStrategy)provider.Create(definition);
        return _strategy;
    }

    private Dictionary<string, string[]> _notionals = new(StringComparer.Ordinal);

    // Use the instrument's contract multiplier and settlement convention for each actual execution.
    internal void CaptureNotionals(BacktestEngine engine) => _notionals = Notionals(engine);

    internal static Dictionary<string, string[]> Notionals(BacktestEngine engine)
    {
        Dictionary<string, string[]> notionals = new(StringComparer.Ordinal);
        foreach (var position in engine.Cache.Positions().Where(p => p.IsClosed))
        {
            var instrument = engine.Cache.Instrument(position.MarketKey);
            if (instrument is null) { continue; }
            notionals.Add(position.Id.Value, position.Events.Select(fill =>
                instrument.NotionalValue(fill.LastQty, fill.LastPx).ToString()).ToArray());
        }
        return notionals;
    }

    public void Write(string runId, CancellationToken ct)
    {
        var strategy = _strategy ?? throw new InvalidOperationException("The document strategy did not run.");
        ct.ThrowIfCancellationRequested();
        string directory = Path.GetFullPath(Path.Combine(output, runId));
        if (!Directory.Exists(directory))
        {
            throw new InvalidOperationException($"Missing document diagnostics run directory '{directory}'.");
        }
        using var writer = new StreamWriter(Path.Combine(directory, "decisions.jsonl"));
        foreach (var decision in strategy.Decisions)
        {
            ct.ThrowIfCancellationRequested();
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                decision.Kind, decision.NodeId, decision.Message, decision.Values, at = decision.EventTime.ToDateTimeOffset(),
            }, JsonSerializerOptions.Web));
        }
        File.WriteAllText(Path.Combine(directory, "frames.json"), JsonSerializer.Serialize(
            new { strategy.BarFrames, strategy.TickFrames, warmup = strategy.Warmup.Select(w => new { w.Received, w.Needed, w.Done }), fillNotionals = _notionals }, JsonSerializerOptions.Web));
        Console.Error.WriteLine($"Document diagnostics written to '{Path.Combine(directory, "decisions.jsonl")}' and '{Path.Combine(directory, "frames.json")}'.");
    }
}
