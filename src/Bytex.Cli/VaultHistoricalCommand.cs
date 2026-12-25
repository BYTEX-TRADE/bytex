using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;
using Bytex.Data;
using Bytex.Documents;
using Bytex.Documents.Runtime;

namespace Bytex.Cli;

// Private, versioned process boundary. Never route a grant through options, a config file,
// the ambient plugin registry, error diagnostics or the normal catalog scheme registry.
internal static class VaultHistoricalCommand
{
    internal const int MaxRequestBytes = 4 * 1024 * 1024;
    private const int MaxPoints = 256;
    private sealed record Request(int Version, VaultArchiveGrant Grant, BacktestRunConfig? Run = null,
        BacktestBatchConfig? Batch = null, bool IncludeEvidence = false);

    internal static async Task<int> RunAsync(string[] args)
    {
        if (args is not ["vault", "historical"] || !Console.IsInputRedirected)
        {
            Console.Error.WriteLine("Expected vault historical with a private stdin request.");
            return 2;
        }

        using var cancel = new CancellationTokenSource();
        void Interrupt(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            cancel.Cancel();
        }

        Console.CancelKeyPress += Interrupt;
        try
        {
            using var input = Console.OpenStandardInput();
            byte[] output = await ExecuteAsync(input, cancel.Token).ConfigureAwait(false);
            await Console.OpenStandardOutput().WriteAsync(output, cancel.Token).ConfigureAwait(false);
            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Vault execution cancelled or expired.");
            return 3;
        }
        catch (Exception)
        {
            // The request and even a parser's exception can contain confidential grant material.
            Console.Error.WriteLine("Vault authorization, archive verification or historical execution failed.");
            return 1;
        }
        finally { Console.CancelKeyPress -= Interrupt; }
    }

    internal static async Task<byte[]> ExecuteAsync(Stream input, CancellationToken ct)
    {
        var options = BytexJson.CreateStrict();
        options.PropertyNameCaseInsensitive = false;
        options.AllowDuplicateProperties = false;
        options.RespectRequiredConstructorParameters = true;
        var buffer = new byte[MaxRequestBytes + 1];
        Request request;
        try
        {
            int length = await input.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct)
                .ConfigureAwait(false);
            if (length is 0 or > MaxRequestBytes) { throw new InvalidDataException("Invalid request length."); }
            request = JsonSerializer.Deserialize<Request>(buffer.AsSpan(0, length), options)
                ?? throw new InvalidDataException("Missing Vault request.");
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }

        if (request.Version != 2 || request.Grant == null || (request.Run == null) == (request.Batch == null))
        {
            throw new InvalidDataException("Expected version 2 and a single run or batch.");
        }
        var run = request.Run ?? request.Batch!.Run;
        if (run == null ||
            run.Strategies is not [{ ProviderId: DocumentStrategyProvider.ProviderId } strategy] ||
            HasExternalDocumentPath(strategy.Payload) ||
            run.RuntimeModules.Count != 0 || run.OutputDirectory != null)
        {
            throw new InvalidDataException("Expected one self-contained historical document.");
        }
        if (request.Batch is { } batch)
        {
            if (TargetsExternalDocumentPath(batch))
            {
                throw new InvalidDataException("Expected one self-contained historical document.");
            }

            // Bound the cross-product before the native planner allocates the grid.
            int points = checked(Math.Max(1, batch.Instruments.Count) * Math.Max(1, batch.Periods.Count) *
                Math.Max(1, batch.ParameterSets.Count));
            foreach (var sweep in batch.Sweeps)
            {
                points = checked(points * Math.Max(1, sweep.Values.Count));
            }
            if (points > MaxPoints) { throw new InvalidDataException("Oversized Vault batch."); }
        }

        var captured = new CaptureProvider();
        var registry = new PluginRegistry();
        registry.AddStrategyProvider(captured);
        var node = new BacktestNode(registry);
        if (request.IncludeEvidence)
        {
            node.VaultMetadata = captured.MetadataAsync;
            node.PrimaryDispatch = captured.Observe;
            node.BeforeReport = captured.Complete;
        }
        VaultHistoricalReceipt receipt = request.Run != null
            ? await node.RunVaultHistoricalAsync(request.Run, request.Grant, ct).ConfigureAwait(false)
            : await node.RunVaultHistoricalBatchAsync(request.Batch!, request.Grant, ct).ConfigureAwait(false);
        if (captured.Decisions.Count != receipt.Runs.Count)
        {
            throw new InvalidDataException("Incomplete Vault strategy reports.");
        }
        Dictionary<string, object> response = new()
        {
            ["version"] = 2,
            ["archiveRevision"] = receipt.ArchiveRevision,
            ["transportPin"] = receipt.TransportPin,
            ["sourceDigest"] = receipt.SourceDigest,
            ["generation"] = receipt.Generation,
            ["runs"] = receipt.Runs.Select((row, index) =>
            {
                ct.ThrowIfCancellationRequested();
                var result = Capture(row.Result, captured.Decisions[index]);
                Dictionary<string, object> fields = new()
                {
                    ["index"] = index, ["count"] = row.Count, ["warmupCount"] = row.WarmupCount,
                    ["dataSha256"] = row.DataSha256, ["configurationSha256"] = row.ConfigurationSha256,
                    ["resultSha256"] = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(result))),
                    ["result"] = result,
                };
                if (request.IncludeEvidence)
                {
                    // Preserve the full report separately from the normalized economic comparison.
                    fields["report"] = JsonSerializer.Deserialize<JsonElement>(ReportWriter.ToJson(row.Result, false));
                    fields["frames"] = captured.Frames[index];
                    fields["parameterOverrides"] = captured.Overrides[index];
                    fields["benchmark"] = captured.Benchmarks[index];
                    fields["decisions"] = captured.Decisions[index].Select(d => new
                    {
                        kind = d.Kind, nodeId = d.NodeId, message = d.Message, values = d.Values,
                        at = d.EventTime.ToDateTimeOffset()
                    });
                }
                return fields;
            }),
        };
        if (request.IncludeEvidence)
        {
            byte[] snapshot = captured.Snapshot ?? throw new InvalidDataException("Missing Vault evidence.");
            response["snapshotSha256"] = Convert.ToHexString(SHA256.HashData(snapshot));
            response["snapshotBase64"] = snapshot;
            response["instrumentsBase64"] = captured.Instruments;
        }
        return JsonSerializer.SerializeToUtf8Bytes(response);
    }

    private static bool HasExternalDocumentPath(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object &&
        payload.EnumerateObject().Any(p => p.Name.Equals("documentPath", StringComparison.OrdinalIgnoreCase));

    private static bool TargetsExternalDocumentPath(BacktestBatchConfig batch) =>
        batch.Sweeps?.Any(s => s is not null && TargetsDocumentPath(s.Path)) == true ||
        batch.ParameterSets?.Any(ps => ps is not null && ps.Values?.Keys.Any(TargetsDocumentPath) == true) == true ||
        batch.InstrumentPaths?.Any(TargetsDocumentPath) == true ||
        batch.CandleSeriesPaths?.Any(TargetsDocumentPath) == true;

    private static bool TargetsDocumentPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string first = path.Split('.', 2)[0];
        return first.Equals("documentPath", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class CaptureProvider : IStrategyProvider
    {
        private readonly DocumentStrategyProvider _provider = new();
        internal List<List<StrategyEvent>> Decisions { get; } = [];
        internal byte[]? Snapshot { get; private set; }
        internal List<byte[]> Instruments { get; } = [];
        internal List<object> Frames { get; } = [];
        internal List<JsonElement> Overrides { get; } = [];
        internal List<List<Sample>> Benchmarks { get; } = [];
        internal sealed record Sample(long at, decimal close);
        private DocumentStrategy? _strategy;
        private List<Sample> _samples = [];
        private int _month;
        private int _first;

        internal async Task MetadataAsync(VaultArchiveStore session, CancellationToken ct)
        {
            Snapshot = session.SnapshotReceipt.ToArray();
            foreach (var file in session.List("instruments"))
            {
                await using var stream = await session.OpenReadAsync(file.Key, ct).ConfigureAwait(false);
                byte[] bytes = new byte[checked((int)stream.Length)];
                await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
                Instruments.Add(bytes);
            }
        }

        // Preserve only two primary closes per UTC month for the holding benchmark.
        internal void Observe(Bytex.Core.Model.Data.Bar bar)
        {
            var date = bar.EventTime.ToDateTimeOffset();
            int month = date.Year * 12 + date.Month;
            var sample = new Sample(bar.EventTime.Value, bar.Close.Value);
            if (_samples.Count == 0 || _month != month)
            {
                _month = month;
                _first = _samples.Count;
                _samples.Add(sample);
            }
            else if (_samples.Count == _first + 1) { _samples.Add(sample); }
            else { _samples[^1] = sample; }
        }

        internal void Complete(BacktestEngine engine)
        {
            var strategy = _strategy ?? throw new InvalidDataException("Missing Vault strategy.");
            Benchmarks.Add(_samples);
            _samples = [];
            Frames.Add(new
            {
                barFrames = strategy.BarFrames, tickFrames = strategy.TickFrames,
                warmup = strategy.Warmup.Select(w => new { received = w.Received, needed = w.Needed, done = w.Done }).ToArray(),
                fillNotionals = DocumentDiagnostics.Notionals(engine),
            });
        }
        public string Id => _provider.Id;
        public IReadOnlyList<StrategyDescriptor> Describe() => _provider.Describe();
        public ValidationResult Validate(StrategyDefinition definition) => _provider.Validate(definition);
        public Strategy Create(StrategyDefinition definition)
        {
            var strategy = (DocumentStrategy)_provider.Create(definition);
            List<StrategyEvent> decisions = [];
            strategy.HistoricalEvidence = decisions.Add;
            Decisions.Add(decisions);
            _strategy = strategy;
            Overrides.Add(definition.Payload.TryGetProperty("parameterOverrides", out var args)
                ? args : JsonSerializer.SerializeToElement(new { }));
            return strategy;
        }
    }

    private static JsonElement Capture(BacktestResult result, IReadOnlyList<StrategyEvent> decisions)
    {
        if (result.FaultedStrategies.Count != 0) { throw new InvalidDataException("A strategy faulted."); }
        var report = JsonNode.Parse(ReportWriter.ToJson(result, indented: false))!.AsObject();
        foreach (var field in new[] { "runId", "moduleHostId", "traderId", "runStarted", "runFinished", "elapsedSeconds" })
        {
            report.Remove(field);
        }
        foreach (var table in new[] { "orders", "fills", "positions", "accounts", "funding", "liquidations", "leverages" })
        {
            if (report[table] is not JsonArray rows) { continue; }
            foreach (var record in rows)
            {
                JsonObject row = record!.AsObject();
                foreach (var field in new[] { "clientOrderId", "venueOrderId", "tradeId", "positionId", "strategyId", "accountId" })
                {
                    row.Remove(field);
                }
            }
        }

        // All decision records, including skips and failed signals, except start/stop diagnostics.
        report["signals"] = JsonSerializer.SerializeToNode(decisions.Where(d => d.Kind != "lifecycle").Select(d => new
        {
            eventTime = d.EventTime.Value,
            kind = d.Kind,
            nodeId = d.NodeId,
            message = d.Message,
            values = d.Values.Where(kv => kv.Key is not ("clientOrderId" or "position"))
                .OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => kv.Value)
        }));
        return JsonSerializer.SerializeToElement(report);
    }
}
