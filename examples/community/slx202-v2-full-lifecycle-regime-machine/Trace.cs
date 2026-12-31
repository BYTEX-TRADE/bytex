#:property PublishAot=false
#:project ../../../src/Bytex.Backtest/Bytex.Backtest.csproj
#:project ../../../src/Bytex.Documents/Bytex.Documents.csproj

// Optional read-only observer for a second run of the unmodified JSON document.
// dotnet run --file Trace.cs -- <backtest.json> <temporary-output.jsonl>
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Serialization;
using Bytex.Documents;
using Bytex.Documents.Runtime;

if (args.Length != 2)
{
    throw new ArgumentException("Supply the backtest config and a new trace filename outside the example.");
}

var cfg = JsonSerializer.Deserialize<BacktestRunConfig>(File.ReadAllText(args[0]), BytexJson.Options)!;
var node = new BacktestNode();
node.Registry.AddStrategyProvider(new DocumentStrategyProvider());
using var engine = await node.BuildEngineAsync(cfg);
var doc = engine.ModuleHost.Strategies.OfType<DocumentStrategy>().Single();
var series = cfg.Data.Single().CandleSeries!.Value;
using StreamWriter log = new(new FileStream(args[1], FileMode.CreateNew));
using StreamWriter events = new(new FileStream(args[1] + ".events", FileMode.CreateNew));

// Lower priority than the document. Read the post-transition phase and the frame it just evaluated.
engine.TradingRuntime.MessageBus.Subscribe(Topics.Bars(series), data =>
{
    var snapshot = doc.LastValues;
    var bar = (Bar)data;
    log.WriteLine(JsonSerializer.Serialize(new
    {
        time = bar.EventTime.Value,
        phase = doc.CurrentPhase,
        daily = snapshot["daily:ok"],
        pnl = snapshot["daily:todayPnl"],
        ready = snapshot["rest:ok"],
        count = snapshot["session:count"],
    }));
}, priority: -100);
engine.Run(cfg.Start, cfg.End);
var result = engine.GetResult();
if (result.FaultedStrategies.Count != 0 || engine.ModuleHost.RuntimeModules.Any(m => m.IsFaulted))
{
    throw new InvalidOperationException("The decision replay faulted.");
}

Console.WriteLine($"{result.Fills.Count} fills, {doc.Decisions.Count} decisions, final phase {doc.CurrentPhase}");
foreach (var decision in doc.Decisions)
{
    events.WriteLine(JsonSerializer.Serialize(new
    {
        time = decision.EventTime.Value,
        kind = decision.Kind,
        node = decision.NodeId,
        message = decision.Message,
    }));
}
