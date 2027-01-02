using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Validation;

public enum FindingLevel
{
    Info,
    Warning,
    Block,
}

public sealed record Finding(FindingLevel Level, string Code, string Message, string? NodeId = null, string? Port = null, string? Fix = null)
{
    public override string ToString() => $"{Level.ToString().ToUpperInvariant()} {Code}{(NodeId is null ? string.Empty : " [" + NodeId + "]")}: {Message}";
}

public sealed record ValidationReport(IReadOnlyList<Finding> Findings, string StoppedAt)
{
    public IEnumerable<Finding> Blocks => Findings.Where(f => f.Level == FindingLevel.Block);

    public IEnumerable<Finding> Warnings => Findings.Where(f => f.Level == FindingLevel.Warning);

    public IEnumerable<Finding> Infos => Findings.Where(f => f.Level == FindingLevel.Info);

    public bool IsValid => !Blocks.Any();

    public static ValidationReport Empty { get; } = new([], "context");
}

public sealed record ValidatorOptions
{
    public int MaxNodes { get; init; } = 200;

    public int MaxEdges { get; init; } = 400;

    public int MaxPhases { get; init; } = 8;

    public int MaxParameters { get; init; } = 32;

    public int MaxLookback { get; init; } = 5000;

    public static ValidatorOptions Default { get; } = new();
}

/// <summary>What the context layer needs from the outside world: instruments and available data.</summary>
public interface IValidationContext
{
    /// <summary>False when the context cannot look instruments up at all; the context layer is then skipped rather than failed.</summary>
    bool ProvidesInstruments { get; }

    Instrument? Instrument(MarketKey id);

    (UnixNanos Start, UnixNanos End)? DataRange(CandleSeries candleSeries);

    TradingEnvironment TargetEnvironment { get; }
}

public sealed class EmptyValidationContext : IValidationContext
{
    public EmptyValidationContext(TradingEnvironment target = TradingEnvironment.Backtest)
    {
        TargetEnvironment = target;
    }

    public TradingEnvironment TargetEnvironment { get; }

    public bool ProvidesInstruments => false;

    public Instrument? Instrument(MarketKey id) => null;

    public (UnixNanos Start, UnixNanos End)? DataRange(CandleSeries candleSeries) => null;
}

public static class Codes
{
    public const string SchemaVersion = "SCHEMA_VERSION";
    public const string NameMissing = "NAME_MISSING";
    public const string InstrumentMissing = "INSTRUMENT_MISSING";
    public const string MarketKeyInvalid = "INSTRUMENT_ID_INVALID";
    public const string CandleSeriesMissing = "BARTYPE_MISSING";
    public const string CandleSeriesInvalid = "BARTYPE_INVALID";
    public const string ParameterDuplicate = "PARAMETER_DUPLICATE";
    public const string ParameterInvalid = "PARAMETER_INVALID";
    public const string ParameterUnknown = "PARAMETER_UNKNOWN";
    public const string NodeIdDuplicate = "NODE_ID_DUPLICATE";
    public const string NodeTypeUnknown = "NODE_TYPE_UNKNOWN";
    public const string NodeNotRunnable = "NODE_NOT_RUNNABLE";

    /// <summary>A node whose type comes from a provider the document declared and this engine has not loaded (R13.8).</summary>
    public const string NodeProviderMissing = "NODE_PROVIDER_MISSING";

    /// <summary>The document asks to be evaluated on something this engine does not evaluate on (R13.7).</summary>
    public const string EvaluationUnknown = "EVALUATION_UNKNOWN";

    /// <summary>The document asks for tick evaluation, which is worth knowing about before a run rather than after.</summary>
    public const string EvaluationOnTicks = "EVALUATION_ON_TICKS";

    /// <summary>A node whose type is nobody's: not built in, and not covered by anything the document declared.</summary>
    public const string NodeProviderUndeclared = "NODE_PROVIDER_UNDECLARED";
    public const string LeverageInvalid = "LEVERAGE_INVALID";
    public const string ParamMissing = "PARAM_MISSING";
    public const string ParamInvalid = "PARAM_INVALID";
    public const string ParamUnknown = "PARAM_UNKNOWN";
    public const string ParamOutOfRange = "PARAM_OUT_OF_RANGE";
    public const string EdgeDangling = "EDGE_DANGLING";
    public const string PortUnknown = "PORT_UNKNOWN";
    public const string PortTypeMismatch = "PORT_TYPE_MISMATCH";
    public const string InputMultiple = "INPUT_MULTIPLE";
    public const string InputRequired = "INPUT_REQUIRED";
    public const string GraphCycle = "GRAPH_CYCLE";
    public const string CapExceeded = "CAP_EXCEEDED";
    public const string PhaseDuplicate = "PHASE_DUPLICATE";
    public const string PhaseNodeUnknown = "PHASE_NODE_UNKNOWN";
    public const string PhaseInitial = "PHASE_INITIAL";
    public const string TransitionInvalid = "TRANSITION_INVALID";
    public const string NoEntry = "NO_ENTRY";
    public const string NoExit = "NO_EXIT";
    public const string Contradiction = "CONTRADICTION";
    public const string UnreachablePhase = "UNREACHABLE_PHASE";
    public const string TargetInsideStop = "TARGET_INSIDE_STOP";
    public const string SizingNeedsStop = "SIZING_NEEDS_STOP";
    public const string OrderCannotBeWorked = "ORDER_CANNOT_BE_WORKED";
    public const string DisconnectedNode = "DISCONNECTED_NODE";
    public const string NodeModeNotAllowed = "NODE_MODE_NOT_ALLOWED";
    public const string LiveAiEventCondition = "LIVE_AI_EVENT_CONDITION";
    public const string LookbackTooLong = "LOOKBACK_TOO_LONG";
    public const string InstrumentUnknown = "INSTRUMENT_UNKNOWN";
    public const string Precision = "PRECISION";
    public const string MinQuantity = "MIN_QUANTITY";
    public const string MinNotional = "MIN_NOTIONAL";
    public const string ShortOnSpot = "SHORT_ON_SPOT";
    public const string DataRangeInsufficient = "DATA_RANGE_INSUFFICIENT";
    public const string FeesInvalid = "FEES_INVALID";
}

/// <summary>
/// Validates a document in three layers: structural (schema and graph), semantic (does the strategy make sense),
/// and context (instruments and data). Findings carry reason codes so the builder and the assistant can act on them.
/// </summary>
public sealed class DocumentValidator
{
    private static readonly HashSet<string> EntryTypes = new(StringComparer.Ordinal) { "act.order", "act.bracket", "act.ladder", "act.grid" };
    private static readonly HashSet<string> ExitTypes = new(StringComparer.Ordinal) { "risk.exit", "act.bracket", "act.close", "act.trail", "act.moveStop", "act.grid", "flow.completeRun" };

    private readonly NodeCatalog _catalog;
    private readonly ValidatorOptions _options;

    public DocumentValidator(NodeCatalog? catalog = null, ValidatorOptions? options = null)
    {
        _catalog = catalog ?? NodeCatalog.Default;
        _options = options ?? ValidatorOptions.Default;
    }

    public ValidationReport Validate(StrategyDocument document, IValidationContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        context ??= new EmptyValidationContext();
        List<Finding> findings = new();

        Structural(document, findings);
        if (findings.Any(f => f.Level == FindingLevel.Block))
        {
            return new ValidationReport(findings, "structural");
        }

        Semantic(document, context, findings);
        if (findings.Any(f => f.Level == FindingLevel.Block))
        {
            return new ValidationReport(findings, "semantic");
        }

        Context(document, context, findings);
        return new ValidationReport(findings, "context");
    }

    internal ValidationReport ValidateConfigured(DocumentStrategyConfig config)
    {
        StrategyDocument doc = config.Document;
        var context = new EmptyValidationContext(config.Environment ?? TradingEnvironment.Backtest);
        ValidationReport saved = Validate(doc, context);
        if (!saved.IsValid || config.ParameterOverrides is not { Count: > 0 } overrides)
        {
            return saved;
        }

        foreach ((string key, decimal value) in overrides)
        {
            ParameterDef? parameter = doc.Parameters.FirstOrDefault(p => p.Name == key);
            if (parameter is null || parameter.Type is not ("decimal" or "int" or "bool") ||
                (parameter.Type == "int" && value != decimal.Truncate(value)) ||
                (parameter.Type == "bool" && value is not (0m or 1m)))
            {
                return new ValidationReport([new Finding(FindingLevel.Block, Codes.ParameterInvalid,
                    $"Invalid numeric override for parameter '{key}'.")], "structural");
            }
        }

        return Validate(doc with
        {
            Parameters = doc.Parameters.Select(p => overrides.TryGetValue(p.Name, out decimal value)
                ? p with { Value = DocumentJson.FormatDecimal(value) } : p).ToList(),
        }, context);
    }

    internal static bool SupportsVersion(string? version) =>
        version is { Length: > 2 } && version.StartsWith("2.", StringComparison.Ordinal)
        && version.AsSpan(2).IndexOfAnyExceptInRange('0', '9') < 0;

    private static bool Named<T>(string text) where T : struct, Enum =>
        Enum.TryParse(text, true, out T parsed) && Enum.IsDefined(parsed)
        && parsed.ToString().Equals(text, StringComparison.OrdinalIgnoreCase);

    // ----- Structural -----

    private void Structural(StrategyDocument doc, List<Finding> f)
    {
        foreach (string problem in doc.Fees?.Problems() ?? [])
        {
            f.Add(new Finding(FindingLevel.Block, Codes.FeesInvalid, problem, Fix: "Use mode 'venue' for the exchange's stored rates, 'custom' with maker and taker fractions, or 'fixed' with perFill."));
        }

        if (!SupportsVersion(doc.SchemaVersion))
        {
            f.Add(new Finding(FindingLevel.Block, Codes.SchemaVersion, $"Schema version '{doc.SchemaVersion}' is unsupported. Public Engine V2 reads 2.x.", Fix: doc.SchemaVersion == "1.0" ? "Convert a copy with bytex migrate document." : "Open the document with a compatible Engine."));
        }

        if (string.IsNullOrWhiteSpace(doc.Name))
        {
            f.Add(new Finding(FindingLevel.Block, Codes.NameMissing, "The strategy has no name."));
        }

        if (doc.Instruments.Count == 0)
        {
            f.Add(new Finding(FindingLevel.Block, Codes.InstrumentMissing, "The document declares no instrument.", Fix: "Add an instrument such as bx-market:v2/BYBIT/BTCUSDT-PERP."));
        }

        if (doc.Account.Leverage < 1m)
        {
            f.Add(new Finding(
                FindingLevel.Block,
                Codes.LeverageInvalid,
                $"Leverage {DocumentJson.FormatDecimal(doc.Account.Leverage)} is below 1, which is not leverage but a fraction of the account.",
                Fix: "Set account.leverage to 1 for no leverage, or to the multiple the strategy is written for."));
        }

        HashSet<string> instrumentRefs = new(StringComparer.Ordinal);
        foreach (InstrumentRef i in doc.Instruments)
        {
            if (string.IsNullOrWhiteSpace(i.Ref))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.MarketKeyInvalid, "Instrument reference cannot be blank."));
            }
            else if (!instrumentRefs.Add(i.Ref))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.MarketKeyInvalid, $"Instrument reference '{i.Ref}' is declared twice."));
            }

            if (!TryParseInstrument(i.MarketKey))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.MarketKeyInvalid, $"Instrument '{i.MarketKey}' is not a valid id (expected bx-market:v2/VENUE/SYMBOL)."));
            }
        }

        if (!EvaluationModes.All.Contains(doc.Evaluation, StringComparer.Ordinal))
        {
            f.Add(new Finding(
                FindingLevel.Block,
                Codes.EvaluationUnknown,
                $"'{doc.Evaluation}' is not something this engine evaluates on.",
                Fix: "Use one of: " + string.Join(", ", EvaluationModes.All) + "."));
        }
        else if (doc.Evaluation != EvaluationModes.BarClose)
        {
            // Not a fault - it is what the document asked for - but the two things it changes are worth reading before
            // the run rather than working out from the numbers afterwards.
            f.Add(new Finding(
                FindingLevel.Warning,
                Codes.EvaluationOnTicks,
                $"This document is evaluated on '{doc.Evaluation}': the graph is walked once per tick as well as once per bar, "
                + "which on a liquid instrument is hundreds of times more work, and the run needs that tick data to be in it at all. "
                + "Indicators still move only at the bar close, so a tick frame compares a live price against figures as of the last close.",
                Fix: "Set evaluation to 'barClose' for one frame per bar, which is what a document does by default."));
        }

        if (doc.CandleSeriesDefinitions.Count == 0)
        {
            f.Add(new Finding(FindingLevel.Block, Codes.CandleSeriesMissing, "The document declares no bar type; the strategy has nothing to evaluate on.", Fix: "Add a bar type, for example 15-minute last-price bars."));
        }

        HashSet<string> seriesRefs = new(StringComparer.Ordinal);
        foreach (CandleSeriesRef b in doc.CandleSeriesDefinitions)
        {
            if (string.IsNullOrWhiteSpace(b.Ref))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.CandleSeriesInvalid, "Bar type reference cannot be blank."));
            }
            else if (!seriesRefs.Add(b.Ref))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.CandleSeriesInvalid, $"Bar type reference '{b.Ref}' is declared twice."));
            }

            if (doc.Instrument(b.Instrument) is null)
            {
                f.Add(new Finding(FindingLevel.Block, Codes.CandleSeriesInvalid, $"Bar type '{b.Ref}' refers to unknown instrument '{b.Instrument}'."));
            }

            if (!Named<SamplingMethod>(b.Aggregation) || !Named<PriceType>(b.PriceType) || !Named<CandleOrigin>(b.Source) || b.Step <= 0)
            {
                f.Add(new Finding(FindingLevel.Block, Codes.CandleSeriesInvalid, $"Bar type '{b.Ref}' has an invalid step, aggregation, price type, or source."));
            }
            else if (b.Source.Equals("computed", StringComparison.OrdinalIgnoreCase)
                && b.PriceType.Equals("mark", StringComparison.OrdinalIgnoreCase)
                && Enum.Parse<SamplingMethod>(b.Aggregation, true) is SamplingMethod.Volume or SamplingMethod.Value
                    or SamplingMethod.VolumeRuns or SamplingMethod.ValueRuns or SamplingMethod.VolumeImbalance or SamplingMethod.ValueImbalance)
            {
                f.Add(new Finding(FindingLevel.Block, Codes.CandleSeriesInvalid,
                    $"Bar type '{b.Ref}' cannot use {b.Aggregation} with computed marks: mark updates carry no volume."));
            }
        }

        HashSet<string> parameterNames = new(StringComparer.Ordinal);
        foreach (ParameterDef p in doc.Parameters)
        {
            if (!parameterNames.Add(p.Name))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.ParameterDuplicate, $"Parameter '{p.Name}' is declared twice."));
            }

            if (ParameterProblem(p) is { } problem)
            {
                f.Add(new Finding(FindingLevel.Block, Codes.ParameterInvalid, $"Parameter '{p.Name}' {problem}"));
            }
        }

        if (doc.Parameters.Count > _options.MaxParameters)
        {
            f.Add(new Finding(FindingLevel.Block, Codes.CapExceeded, $"{doc.Parameters.Count} parameters exceed the cap of {_options.MaxParameters}."));
        }

        if (doc.Nodes.Count > _options.MaxNodes)
        {
            f.Add(new Finding(FindingLevel.Block, Codes.CapExceeded, $"{doc.Nodes.Count} nodes exceed the cap of {_options.MaxNodes}."));
        }

        if (doc.Edges.Count > _options.MaxEdges)
        {
            f.Add(new Finding(FindingLevel.Block, Codes.CapExceeded, $"{doc.Edges.Count} edges exceed the cap of {_options.MaxEdges}."));
        }

        if (doc.Phases.Count > _options.MaxPhases)
        {
            f.Add(new Finding(FindingLevel.Block, Codes.CapExceeded, $"{doc.Phases.Count} phases exceed the cap of {_options.MaxPhases}."));
        }

        foreach (RequirementDef requirement in doc.Requires)
        {
            if (string.IsNullOrWhiteSpace(requirement.Prefix) || requirement.Prefix.Contains('.', StringComparison.Ordinal))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.NodeProviderUndeclared, $"'{requirement.Prefix}' is not a provider prefix: it is one word, without a dot."));
            }
        }

        Dictionary<string, NodeDef> nodes = new(StringComparer.Ordinal);
        Dictionary<string, NodeTypeDescriptor> descriptors = new(StringComparer.Ordinal);
        foreach (NodeDef n in doc.Nodes)
        {
            if (string.IsNullOrWhiteSpace(n.Id))
            {
                f.Add(new Finding(FindingLevel.Block, "NODE_ID_INVALID", "Node id cannot be blank."));
                continue;
            }
            if (!nodes.TryAdd(n.Id, n))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.NodeIdDuplicate, $"Node id '{n.Id}' is used twice.", n.Id));
                continue;
            }

            NodeTypeDescriptor? d = _catalog.Find(n.Type);
            if (d is null)
            {
                // A type the document declared a provider for is missing a PLUGIN, not a type: saying so is the
                // difference between a message somebody can act on and one they can only report.
                RequirementDef? declared = Requirement(doc, n.Type);
                f.Add(declared is null
                    ? new Finding(FindingLevel.Block, Codes.NodeTypeUnknown, $"Node '{n.Id}' has unknown type '{n.Type}'.", n.Id, Fix: "Pick a type from the catalog, or load the plugin that provides it and declare it under 'requires'.")
                    : new Finding(FindingLevel.Block, Codes.NodeProviderMissing, $"Node '{n.Id}' needs {declared}, which is not loaded.", n.Id, Fix: $"Load the plugin that provides '{declared.Prefix}.' types, or remove the node."));
                continue;
            }

            if (d.Factory is null)
            {
                // Described but not buildable here: a plugin has to supply the type before a document naming it runs.
                f.Add(new Finding(FindingLevel.Block, Codes.NodeNotRunnable, $"Node '{n.Id}' of type '{n.Type}' has no runtime in this engine.", n.Id));
            }

            descriptors[n.Id] = d;
            ValidateParams(doc, n, d, parameterNames, f);
        }

        // Edges
        Dictionary<string, Dictionary<string, string>> inputs = new(StringComparer.Ordinal);
        Dictionary<string, List<string>> adjacency = new(StringComparer.Ordinal);
        foreach (EdgeDef e in doc.Edges)
        {
            (string fromNode, string fromPort) = EdgeDef.Split(e.From);
            (string toNode, string toPort) = EdgeDef.Split(e.To);
            if (!nodes.ContainsKey(fromNode) || !nodes.ContainsKey(toNode))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.EdgeDangling, $"Edge {e.From} → {e.To} refers to a node that does not exist."));
                continue;
            }

            if (nodes[fromNode].Disabled || nodes[toNode].Disabled)
            {
                continue;
            }

            if (!descriptors.TryGetValue(fromNode, out NodeTypeDescriptor? fromDesc) || !descriptors.TryGetValue(toNode, out NodeTypeDescriptor? toDesc))
            {
                // The node is in the document; its type is not in this catalog, and it has already said so. Reporting
                // the edge as well, in the words "a node that does not exist", sends somebody hunting for a typo in an
                // id that is perfectly correct - one unloaded plugin reported six blocking findings, of which one was
                // true. The edge still counts as a connection, so the nodes it fed are not reported as unconnected
                // either: what is wrong is the missing type, said once.
                (inputs.TryGetValue(toNode, out Dictionary<string, string>? partial) ? partial : inputs[toNode] = new Dictionary<string, string>(StringComparer.Ordinal))[toPort] = e.From;
                (adjacency.TryGetValue(fromNode, out List<string>? edges) ? edges : adjacency[fromNode] = new List<string>()).Add(toNode);
                continue;
            }

            PortSpec? output = fromDesc.Output(fromPort);
            PortSpec? input = toDesc.Input(toPort);
            if (output is null)
            {
                f.Add(new Finding(FindingLevel.Block, Codes.PortUnknown, $"Node '{fromNode}' ({fromDesc.Type}) has no output '{fromPort}'.", fromNode, fromPort));
                continue;
            }

            if (input is null)
            {
                f.Add(new Finding(FindingLevel.Block, Codes.PortUnknown, $"Node '{toNode}' ({toDesc.Type}) has no input '{toPort}'.", toNode, toPort));
                continue;
            }

            if (!PortSpec.Compatible(output.Kind, input.Kind))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.PortTypeMismatch, $"Cannot wire {output.Kind} output {e.From} into {input.Kind} input {e.To}.", toNode, toPort));
            }

            Dictionary<string, string> map = inputs.TryGetValue(toNode, out Dictionary<string, string>? existing) ? existing : inputs[toNode] = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!map.TryAdd(toPort, e.From))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.InputMultiple, $"Input {e.To} has more than one incoming edge.", toNode, toPort, "Use an 'All of' or 'Any of' node to combine conditions."));
            }

            (adjacency.TryGetValue(fromNode, out List<string>? list) ? list : adjacency[fromNode] = new List<string>()).Add(toNode);
        }

        foreach ((string id, NodeTypeDescriptor d) in descriptors)
        {
            NodeDef node = nodes[id];
            if (node.Disabled)
            {
                continue;
            }

            foreach (PortSpec input in d.Inputs.Where(p => p.Required))
            {
                if (!inputs.TryGetValue(id, out Dictionary<string, string>? map) || !map.ContainsKey(input.Name))
                {
                    f.Add(new Finding(FindingLevel.Block, Codes.InputRequired, $"Node '{id}' ({d.DisplayName}) needs its '{input.Name}' input connected.", id, input.Name));
                }
            }
        }

        if (HasCycle(nodes.Keys, adjacency, out string? cycleNode))
        {
            f.Add(new Finding(FindingLevel.Block, Codes.GraphCycle, $"The graph contains a cycle through node '{cycleNode}'.", cycleNode, Fix: "Break the loop with a latch or a delay node."));
        }

        // Phases and transitions
        HashSet<string> phaseIds = new(StringComparer.Ordinal);
        int initial = 0;
        foreach (PhaseDef p in doc.Phases)
        {
            if (string.IsNullOrWhiteSpace(p.Id))
            {
                f.Add(new Finding(FindingLevel.Block, "PHASE_ID_INVALID", "Phase id cannot be blank."));
            }
            else if (!phaseIds.Add(p.Id))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.PhaseDuplicate, $"Phase id '{p.Id}' is used twice."));
            }

            if (p.Initial)
            {
                initial++;
            }

            foreach (string nodeId in p.Nodes)
            {
                if (!nodes.ContainsKey(nodeId))
                {
                    f.Add(new Finding(FindingLevel.Block, Codes.PhaseNodeUnknown, $"Phase '{p.Id}' lists unknown node '{nodeId}'."));
                }
            }
        }

        if (doc.Phases.Count > 0 && initial != 1)
        {
            f.Add(new Finding(FindingLevel.Block, Codes.PhaseInitial, "Exactly one phase must be marked initial.", Fix: "Mark the entry phase as initial."));
        }

        foreach (TransitionDef t in doc.Transitions)
        {
            if (!phaseIds.Contains(t.From) || !phaseIds.Contains(t.To))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.TransitionInvalid, $"Transition {t.From} → {t.To} refers to an unknown phase."));
                continue;
            }

            (string onNode, string onPort) = EdgeDef.Split(t.On);
            if (!descriptors.TryGetValue(onNode, out NodeTypeDescriptor? d) || d.Output(onPort) is not { } port)
            {
                f.Add(new Finding(FindingLevel.Block, Codes.TransitionInvalid, $"Transition {t.From} → {t.To} fires on unknown port '{t.On}'."));
            }
            else if (port.Kind is not (ValueKind.Pulse or ValueKind.Bool))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.TransitionInvalid, $"Transition {t.From} → {t.To} must fire on a pulse or condition port, not {port.Kind}.", onNode, onPort));
            }
            else if (doc.Phases.Any(p => p.Nodes.Contains(onNode)) && !doc.Phases.Any(p => p.Id == t.From && p.Nodes.Contains(onNode)))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.TransitionInvalid, $"Trigger '{t.On}' is inactive in phase '{t.From}'.", onNode, onPort));
            }
        }
    }

    private void ValidateParams(StrategyDocument doc, NodeDef node, NodeTypeDescriptor d, HashSet<string> parameterNames, List<Finding> f)
    {
        JsonElement? raw = node.Params;
        if (raw is { ValueKind: not JsonValueKind.Object and not JsonValueKind.Undefined and not JsonValueKind.Null })
        {
            f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid, $"Node '{node.Id}' params must be an object.", node.Id));
            return;
        }

        ValidateParamObject(doc, node.Id, d.Params, raw, parameterNames, f, string.Empty);
    }

    private static string? ParameterProblem(ParameterDef p)
    {
        if (string.IsNullOrWhiteSpace(p.Name)) { return "has a blank name."; }
        if (p.Value is null) { return "requires a value."; }
        switch (p.Type)
        {
            case "bool":
                return p.Value is "0" or "1" || bool.TryParse(p.Value, out _) ? null : "must be true, false, 0 or 1.";
            case "string":
                return null;
            case "enum":
                return p.Choices is { Count: > 0 } choices && !choices.Any(string.IsNullOrWhiteSpace)
                    && choices.Distinct(StringComparer.Ordinal).Count() == choices.Count
                    && choices.Contains(p.Value, StringComparer.Ordinal) ? null : "needs distinct, nonblank choices including its value.";
            case "decimal":
            case "int":
                bool Read(string? text, out decimal amount) => TryDec(text, out amount)
                    && (p.Type != "int" || (amount == decimal.Truncate(amount) && amount is >= int.MinValue and <= int.MaxValue));
                if (!Read(p.Value, out var value)) { return $"has an invalid {p.Type} value '{p.Value}'."; }
                decimal min = decimal.MinValue;
                decimal max = decimal.MaxValue;
                if (p.Min is not null && !Read(p.Min, out min)) { return $"has an invalid minimum '{p.Min}'."; }
                if (p.Max is not null && !Read(p.Max, out max)) { return $"has an invalid maximum '{p.Max}'."; }
                if (p.Step is not null && (!Read(p.Step, out decimal step) || step <= 0m)) { return "requires a positive numeric step."; }
                if (min > max) { return "has a minimum greater than its maximum."; }
                if (value < min) { return $"value {p.Value} is below its minimum {p.Min}."; }
                if (value > max) { return $"value {p.Value} is above its maximum {p.Max}."; }
                return null;
            default:
                return $"has unsupported type '{p.Type}'.";
        }
    }

    private void ValidateParamObject(StrategyDocument doc, string nodeId, IReadOnlyList<ParamSpec> specs, JsonElement? raw, HashSet<string> parameterNames, List<Finding> f, string prefix)
    {
        if (raw is { ValueKind: JsonValueKind.Object } settings)
        {
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in settings.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid, $"Node '{nodeId}' has a duplicate parameter '{prefix}{property.Name}'.", nodeId));
                }
            }
        }

        Dictionary<string, (ParamSpec Spec, string Path, decimal Value)> resolvedNumbers = new(StringComparer.Ordinal);
        List<(ParamSpec Spec, ChoiceSpec Choice)> activeChoices = new();

        foreach (ParamSpec spec in specs)
        {
            JsonElement? value = raw is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(spec.Name, out JsonElement v) && v.ValueKind != JsonValueKind.Null ? v : null;
            string path = prefix + spec.Name;
            if (value is null)
            {
                if (spec.Required && spec.Type != ParamType.Object)
                {
                    f.Add(new Finding(FindingLevel.Block, Codes.ParamMissing, $"Node '{nodeId}' is missing required parameter '{path}'.", nodeId));
                }
                else if (spec.Type == ParamType.Object && spec.Fields is not null)
                {
                    // Nested defaults apply; still check required nested fields when the object is required.
                    if (spec.Required)
                    {
                        ValidateParamObject(doc, nodeId, spec.Fields, null, parameterNames, f, path + ".");
                    }
                }
                else if (spec.Type is ParamType.Int or ParamType.Decimal && spec.Default is not null && TryDec(spec.Default, out decimal defaultNumber))
                {
                    resolvedNumbers[spec.Name] = (spec, path, defaultNumber);
                }
                else if (spec.Type == ParamType.Enum && spec.Default is not null && spec.Choice(spec.Default) is { } defaultChoice)
                {
                    activeChoices.Add((spec, defaultChoice));
                }

                continue;
            }

            switch (spec.Type)
            {
                case ParamType.Int:
                case ParamType.Decimal:
                    {
                        ParamValue? pv = DocumentJson.ReadParamValue(value.Value);
                        if (pv is null)
                        {
                            f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid, $"Node '{nodeId}' parameter '{path}' must be a number or a parameter reference.", nodeId));
                            break;
                        }

                        decimal? resolved = pv.Value.Literal;
                        if (pv.Value.IsParameter)
                        {
                            if (!parameterNames.Contains(pv.Value.ParameterName!))
                            {
                                f.Add(new Finding(FindingLevel.Block, Codes.ParameterUnknown, $"Node '{nodeId}' parameter '{path}' refers to unknown document parameter '{pv.Value.ParameterName}'.", nodeId));
                                break;
                            }

                            ParameterDef def = doc.Parameter(pv.Value.ParameterName!)!;
                            if (def.Type is not ("int" or "decimal") || !TryDec(def.Value, out decimal dv))
                            {
                                f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid,
                                    $"Node '{nodeId}' parameter '{path}' needs a numeric parameter, but '{def.Name}' is {def.Type}.", nodeId));
                                break;
                            }

                            resolved = dv;
                        }

                        if (resolved is { } r)
                        {
                            if (spec.Type == ParamType.Int && r != Math.Round(r))
                            {
                                f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid, $"Node '{nodeId}' parameter '{path}' must be a whole number.", nodeId));
                            }
                            else if (spec.Type == ParamType.Int && r is < int.MinValue or > int.MaxValue)
                            {
                                f.Add(new Finding(FindingLevel.Block, Codes.ParamOutOfRange, $"Node '{nodeId}' parameter '{path}' is outside the Int32 range.", nodeId));
                                break;
                            }

                            if (spec.Min is not null && TryDec(spec.Min, out decimal min) && r < min)
                            {
                                f.Add(new Finding(FindingLevel.Block, Codes.ParamOutOfRange, $"Node '{nodeId}' parameter '{path}' = {DocumentJson.FormatDecimal(r)} is below the minimum {spec.Min}.", nodeId));
                            }

                            if (spec.Max is not null && TryDec(spec.Max, out decimal max) && r > max)
                            {
                                f.Add(new Finding(FindingLevel.Block, Codes.ParamOutOfRange, $"Node '{nodeId}' parameter '{path}' = {DocumentJson.FormatDecimal(r)} is above the maximum {spec.Max}.", nodeId));
                            }

                            if ((spec.Name is "lookback" or "period") && r > _options.MaxLookback)
                            {
                                f.Add(new Finding(FindingLevel.Block, Codes.LookbackTooLong, $"Node '{nodeId}' looks back {DocumentJson.FormatDecimal(r)} bars; the cap is {_options.MaxLookback}.", nodeId));
                            }

                            resolvedNumbers[spec.Name] = (spec, path, r);
                        }

                        break;
                    }

                case ParamType.Bool:
                    if (value.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid, $"Node '{nodeId}' parameter '{path}' must be true or false.", nodeId));
                    }

                    break;
                case ParamType.Enum:
                    {
                        // The choice may come from a document parameter, so that one switch flips every node that reads it.
                        if (TextReference(value.Value) is { } referenced)
                        {
                            ParameterDef? def = doc.Parameter(referenced);
                            if (def is null)
                            {
                                f.Add(new Finding(FindingLevel.Block, Codes.ParameterUnknown, $"Node '{nodeId}' parameter '{path}' refers to unknown document parameter '{referenced}'.", nodeId));
                            }
                            else if (def.Type != "enum")
                            {
                                f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid, $"Node '{nodeId}' parameter '{path}' refers to document parameter '{referenced}', which is a {def.Type}; a choice needs a parameter of type enum.", nodeId));
                            }
                            else if (spec.Choices is not null)
                            {
                                if (spec.Choice(def.Value) is { } resolvedChoice)
                                {
                                    activeChoices.Add((spec, resolvedChoice));
                                }
                                else
                                {
                                    f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid, $"Node '{nodeId}' parameter '{path}' refers to document parameter '{referenced}' = '{def.Value}', which is not one of: {string.Join(", ", spec.ChoiceValues)}.", nodeId));
                                }
                            }

                            break;
                        }

                        if (value.Value.ValueKind != JsonValueKind.String)
                        {
                            f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid, $"Node '{nodeId}' parameter '{path}' must be one of: {string.Join(", ", spec.ChoiceValues)}.", nodeId));
                        }
                        else if (spec.Choices is not null)
                        {
                            if (spec.Choice(value.Value.GetString()!) is { } selectedChoice)
                            {
                                activeChoices.Add((spec, selectedChoice));
                            }
                            else
                            {
                                f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid, $"Node '{nodeId}' parameter '{path}' must be one of: {string.Join(", ", spec.ChoiceValues)}.", nodeId));
                            }
                        }

                        break;
                    }

                case ParamType.String:
                case ParamType.Time:
                    if (spec.Type == ParamType.String && TextReference(value.Value) is { } text)
                    {
                        ParameterDef? def = doc.Parameter(text);
                        if (def is null)
                        {
                            f.Add(new Finding(FindingLevel.Block, Codes.ParameterUnknown, $"Node '{nodeId}' parameter '{path}' refers to unknown document parameter '{text}'.", nodeId));
                        }
                        else if (def.Type is not ("enum" or "string"))
                        {
                            f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid, $"Node '{nodeId}' parameter '{path}' refers to document parameter '{text}', which is a {def.Type}; a text needs a parameter of type string or enum.", nodeId));
                        }
                    }
                    else if (value.Value.ValueKind != JsonValueKind.String)
                    {
                        f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid, $"Node '{nodeId}' parameter '{path}' must be a string.", nodeId));
                    }
                    else if (spec.Type == ParamType.Time && !TimeOnly.TryParseExact(value.Value.GetString(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    {
                        f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid, $"Node '{nodeId}' parameter '{path}' must be a UTC time HH:mm.", nodeId));
                    }

                    break;
                case ParamType.CandleSeries:
                    if (value.Value.ValueKind != JsonValueKind.String || doc.CandleSeries(value.Value.GetString()!) is null)
                    {
                        f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid, $"Node '{nodeId}' parameter '{path}' must reference a declared bar type.", nodeId, Fix: $"Declared: {string.Join(", ", doc.CandleSeriesDefinitions.Select(b => b.Ref))}."));
                    }

                    break;
                case ParamType.Instrument:
                    if (value.Value.ValueKind != JsonValueKind.String || doc.Instrument(value.Value.GetString()!) is null)
                    {
                        f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid, $"Node '{nodeId}' parameter '{path}' must reference a declared instrument.", nodeId));
                    }

                    break;
                case ParamType.Object:
                    if (value.Value.ValueKind != JsonValueKind.Object)
                    {
                        f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid, $"Node '{nodeId}' parameter '{path}' must be an object.", nodeId));
                    }
                    else if (spec.Fields is not null)
                    {
                        ValidateParamObject(doc, nodeId, spec.Fields, value, parameterNames, f, path + ".");
                    }

                    break;
                default:
                    break;
            }
        }

        // Enforce bounds declared on the selected enum choice for the sibling parameter it governs
        // (e.g. percentOfBalance/riskPercent sizing value <= 100, percentOfBalance dailyLoss limit <= 100).
        foreach ((ParamSpec enumSpec, ChoiceSpec choice) in activeChoices)
        {
            if (choice.Governs is not { } governed || !resolvedNumbers.TryGetValue(governed, out var target))
            {
                continue;
            }

            if (choice.Min is not null && TryDec(choice.Min, out decimal choiceMin) && target.Value < choiceMin)
            {
                bool alreadyReported = target.Spec.Min is not null && TryDec(target.Spec.Min, out decimal specMin) && target.Value < specMin;
                if (!alreadyReported)
                {
                    f.Add(new Finding(
                        FindingLevel.Block,
                        Codes.ParamOutOfRange,
                        $"Node '{nodeId}' parameter '{target.Path}' = {DocumentJson.FormatDecimal(target.Value)} is below the minimum {choice.Min} for {enumSpec.Name} '{choice.Value}'.",
                        nodeId));
                }
            }

            if (choice.Max is not null && TryDec(choice.Max, out decimal choiceMax) && target.Value > choiceMax)
            {
                bool alreadyReported = target.Spec.Max is not null && TryDec(target.Spec.Max, out decimal specMax) && target.Value > specMax;
                if (!alreadyReported)
                {
                    f.Add(new Finding(
                        FindingLevel.Block,
                        Codes.ParamOutOfRange,
                        $"Node '{nodeId}' parameter '{target.Path}' = {DocumentJson.FormatDecimal(target.Value)} is above the maximum {choice.Max} for {enumSpec.Name} '{choice.Value}'.",
                        nodeId));
                }
            }
        }

        // A PARAMETER THIS CATALOG DOES NOT DEFINE STOPS THE RUN. It was a warning, on the reasoning that a document
        // from a newer host may carry one and the run is still sound. The run is not sound: the node cannot honour
        // the parameter under any version, so it runs on a default nobody chose, and a result from it is evidence
        // about a strategy nobody wrote. A misspelled riskPercent is a position sized by something else.
        //
        // Ruled on 2026-09-29 by the host that consumes this engine, whose case was the part the engine cannot see:
        // a builder writes these
        // from the catalog, so an unknown name is unreachable through the interface and zero of its thirty shipped
        // templates produce one; documents there are often written by a model, which is given the findings and can
        // correct a Block on its next turn while having no way to notice a warning; and its canvas pins only Blocks
        // to a node, so as a warning this was a line in a list with nothing marking the node it belonged to.
        //
        // The accepted cost, said out loud: a saved document whose parameter was renamed in a later catalog goes
        // from running with one setting ignored to being refused. That is why the message names the catalog rather
        // than implying a typo - somebody holding such a document needs to know which key to delete and that there
        // is nothing to hunt for.
        if (raw is { ValueKind: JsonValueKind.Object } obj)
        {
            foreach (JsonProperty prop in obj.EnumerateObject())
            {
                if (specs.All(s => !string.Equals(s.Name, prop.Name, StringComparison.Ordinal)))
                {
                    f.Add(new Finding(
                        FindingLevel.Block,
                        Codes.ParamUnknown,
                        $"Node '{nodeId}' sets '{prefix}{prop.Name}', which this engine's catalog does not define for it. "
                        + "The node cannot honour it, so the run would use a default nobody chose.",
                        nodeId,
                        Fix: $"Remove '{prefix}{prop.Name}' from node '{nodeId}', or give it the name this catalog uses - "
                        + "`bytex documents catalog` prints every parameter of every type."));
                }
            }
        }
    }

    private static bool HasCycle(IEnumerable<string> nodes, Dictionary<string, List<string>> adjacency, out string? offender)
    {
        Dictionary<string, int> state = nodes.ToDictionary(n => n, _ => 0, StringComparer.Ordinal);
        foreach (string start in state.Keys.ToList())
        {
            if (state[start] != 0)
            {
                continue;
            }

            Stack<(string Node, int Next)> stack = new();
            stack.Push((start, 0));
            state[start] = 1;
            while (stack.Count > 0)
            {
                (string node, int next) = stack.Pop();
                List<string> targets = adjacency.GetValueOrDefault(node) ?? new List<string>();
                if (next < targets.Count)
                {
                    stack.Push((node, next + 1));
                    string target = targets[next];
                    if (!state.TryGetValue(target, out int s) || s == 0)
                    {
                        state[target] = 1;
                        stack.Push((target, 0));
                    }
                    else if (s == 1)
                    {
                        offender = target;
                        return true;
                    }
                }
                else
                {
                    state[node] = 2;
                }
            }
        }

        offender = null;
        return false;
    }

    // ----- Semantic -----

    private void Semantic(StrategyDocument doc, IValidationContext context, List<Finding> f)
    {
        List<NodeDef> active = doc.Nodes.Where(n => !n.Disabled).ToList();
        // Extensions can declare the same submission pulse or position output as built-in entries.
        if (!active.Any(n => EntryTypes.Contains(n.Type)
            || (_catalog.Find(n.Type) is { Kind: NodeKind.Action, Factory: not null } action
                && (action.Output("submitted")?.Kind == ValueKind.Pulse || action.Output("position")?.Kind == ValueKind.Position))))
        {
            f.Add(new Finding(FindingLevel.Block, Codes.NoEntry, "The strategy never places an order.", Fix: "Add a Place order, Bracket, Ladder, or Grid node."));
        }

        if (!active.Any(n => ExitTypes.Contains(n.Type)))
        {
            f.Add(new Finding(FindingLevel.Warning, Codes.NoExit, "No stop-loss or exit rule protects a position. The run can start only with explicit consent.", Fix: "Add an Exit & risk node fed by the order's position output."));
        }

        Dictionary<string, NodeDef> nodes = active.ToDictionary(n => n.Id, StringComparer.Ordinal);
        Dictionary<string, List<(string Port, string From)>> incoming = new(StringComparer.Ordinal);
        HashSet<string> touched = new(StringComparer.Ordinal);
        foreach (EdgeDef e in doc.Edges)
        {
            (string fromNode, _) = EdgeDef.Split(e.From);
            (string toNode, string toPort) = EdgeDef.Split(e.To);
            if (!nodes.ContainsKey(fromNode) || !nodes.ContainsKey(toNode))
            {
                continue;
            }

            touched.Add(fromNode);
            touched.Add(toNode);
            (incoming.TryGetValue(toNode, out List<(string, string)>? list) ? list : incoming[toNode] = new List<(string, string)>()).Add((toPort, e.From));
        }

        var numbers = ResolveParameters(doc, null);
        var texts = ResolveTextParameters(doc);
        var sources = EvaluationPlan.BarSources(doc, numbers, texts);
        foreach (NodeDef n in active)
        {
            NodeTypeDescriptor? d = _catalog.Find(n.Type);
            if (d is null)
            {
                continue;
            }

            if (d.Kind == NodeKind.Indicator && d.Param("priceType") is not null &&
                new NodeParams(n.Params, numbers, texts).StrOrNull("priceType") is { } requested &&
                sources[n.Id] is { } series && doc.CandleSeries(series) is { } candles &&
                !requested.Equals(candles.PriceType, StringComparison.OrdinalIgnoreCase))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.ParamInvalid,
                    $"Indicator '{n.Id}' requests {requested} but '{series}' provides {candles.PriceType} bars.", n.Id,
                    Fix: "Connect a series with the requested price type or omit the indicator price type."));
            }

            if (!touched.Contains(n.Id) && d.Kind is not (NodeKind.Action or NodeKind.Risk or NodeKind.Flow))
            {
                f.Add(new Finding(FindingLevel.Info, Codes.DisconnectedNode, $"Node '{n.Id}' ({d.DisplayName}) is not connected to anything.", n.Id));
            }

            NodeModes required = context.TargetEnvironment switch { TradingEnvironment.Live => NodeModes.Live, TradingEnvironment.Sandbox => NodeModes.Paper, _ => NodeModes.Lab };
            if (!d.Modes.HasFlag(required))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.NodeModeNotAllowed, $"Node '{n.Id}' ({d.DisplayName}) is not allowed in {context.TargetEnvironment} mode.", n.Id));
            }

            if (context.TargetEnvironment == TradingEnvironment.Live && (d.Kind == NodeKind.Event || n.Type == "risk.noEntryNear"))
            {
                NodeParams p = new(n.Params, new Dictionary<string, decimal>(StringComparer.Ordinal));
                if (p.Bool("includeAiClassified", false) && !doc.Modes.Live.AllowAiAnnotationConditions)
                {
                    f.Add(new Finding(FindingLevel.Block, Codes.LiveAiEventCondition, $"Node '{n.Id}' uses AI-classified events as a condition; in Live this needs the document's opt-in.", n.Id, Fix: "Set modes.live.allowAiAnnotationConditions to true (a warning is shown when the strategy goes live), or switch the node to deterministic feeds."));
                }
            }

            if (n.Type == "risk.exit")
            {
                NodeParams p = new(n.Params, ResolveParameters(doc, null), ResolveTextParameters(doc));
                NodeParams target = p.Obj("target");
                if (target.Str("unit", "r") == "r" && target.Dec("value", 2m) <= 0m)
                {
                    f.Add(new Finding(FindingLevel.Block, Codes.TargetInsideStop, $"Node '{n.Id}': a target of {DocumentJson.FormatDecimal(target.Dec("value", 2m))}R would sit at or behind the stop.", n.Id));
                }
                else if (target.Str("unit", "r") == "percent" && target.Dec("value", 2m) <= 0m)
                {
                    f.Add(new Finding(FindingLevel.Block, Codes.TargetInsideStop, $"Node '{n.Id}' requires a positive percentage target.", n.Id));
                }
            }

            if (n.Type is "act.order" or "act.ladder" or "risk.sizing")
            {
                NodeParams p = new(n.Params, ResolveParameters(doc, null), ResolveTextParameters(doc));
                bool Wired(string port) => incoming.TryGetValue(n.Id, out List<(string Port, string From)>? ins) && ins.Any(i => i.Port == port);
                if (p.Obj("sizing").Str("mode", "fixed") == "riskPercent" && !Wired("quantity") && (n.Type == "act.ladder" || !Wired("stop")))
                {
                    f.Add(new Finding(FindingLevel.Block, Codes.SizingNeedsStop, $"Node '{n.Id}' sizes by risk percent but has no stop price to measure the risk against, so it can never produce a quantity.", n.Id,
                        Fix: n.Type == "act.ladder" ? "A ladder has no stop input: use another sizing mode or wire the quantity input." : "Wire a price into the node's stop input, or use another sizing mode."));
                }
            }

            if (n.Type == "act.order")
            {
                NodeParams p = new(n.Params, ResolveParameters(doc, null), ResolveTextParameters(doc));
                if (p.Obj(OrderWork.Param).Str(OrderWork.Algorithm, OrderWork.None) != OrderWork.None)
                {
                    NodeParams work = p.Obj(OrderWork.Param);
                    if (work.Dec(OrderWork.IntervalMinutes, OrderWork.DefaultIntervalMinutes) > work.Dec(OrderWork.HorizonMinutes, OrderWork.DefaultHorizonMinutes))
                    {
                        f.Add(new Finding(FindingLevel.Block, Codes.OrderCannotBeWorked, $"Node '{n.Id}' requires a work interval no longer than its horizon.", n.Id));
                    }
                    string orderType = p.Str("orderType", "market");
                    if (!OrderWork.WorkableOrderTypes.Contains(orderType))
                    {
                        // An algorithm sends pieces at a pace; there is no pace for an order that is waiting for a price
                        // to be reached, and one cut into pieces before it triggers would not be the order at all.
                        f.Add(new Finding(FindingLevel.Block, Codes.OrderCannotBeWorked,
                            $"Node '{n.Id}' asks for a {orderType} order to be worked in pieces, which no execution algorithm can do.", n.Id,
                            Fix: "Work a market or a limit order, or send this one in one piece."));
                    }

                    if (p.Int("cancelAfterBars", 0) > 0)
                    {
                        // The instruction never reaches a venue, so there is nothing there to cancel: the horizon is
                        // what ends a worked order, and a document saying both would mean one of the two.
                        f.Add(new Finding(FindingLevel.Block, Codes.OrderCannotBeWorked,
                            $"Node '{n.Id}' both works its order in pieces and cancels it after bars; a worked order ends when its horizon is up and cannot be cancelled after bars.", n.Id,
                            Fix: "Set cancelAfterBars to 0 and let the horizon bound the order, or send the order in one piece."));
                    }
                }
            }

            if (n.Type == "ind.psar")
            {
                NodeParams sar = new(n.Params, numbers, texts);
                if (sar.Dec("maximum", 0.2m) < sar.Dec("step", 0.02m))
                {
                    f.Add(new Finding(FindingLevel.Block, Codes.ParamOutOfRange,
                        $"Node '{n.Id}' requires maximum to be at least step.", n.Id));
                }
            }

            if (n.Type is "cond.all")
            {
                CheckContradiction(doc, n, incoming, nodes, f);
            }

            if (d.Kind is NodeKind.Indicator or NodeKind.Level && d.Inputs.Any(i => i.Name == "bars" && i.Required))
            {
                // Handled structurally by InputRequired; nothing more here.
            }
        }

        if (doc.Phases.Count > 0)
        {
            string start = doc.Phases.First(p => p.Initial).Id;
            var outgoing = doc.Transitions.ToLookup(t => t.From, t => t.To, StringComparer.Ordinal);
            HashSet<string> reachable = new(StringComparer.Ordinal) { start };
            Queue<string> pending = new();
            pending.Enqueue(start);
            while (pending.TryDequeue(out string? current))
            {
                foreach (string target in outgoing[current])
                {
                    if (reachable.Add(target))
                    {
                        pending.Enqueue(target);
                    }
                }
            }

            foreach (PhaseDef phase in doc.Phases.Where(p => !reachable.Contains(p.Id)))
            {
                f.Add(new Finding(FindingLevel.Warning, Codes.UnreachablePhase, $"Phase '{phase.Id}' cannot be reached from '{start}'.", Fix: "Add a transition, or remove the phase."));
            }
        }
    }

    private void CheckContradiction(StrategyDocument doc, NodeDef all, Dictionary<string, List<(string Port, string From)>> incoming, Dictionary<string, NodeDef> nodes, List<Finding> f)
    {
        IReadOnlyDictionary<string, decimal> parameters = ResolveParameters(doc, null);
        List<(string Source, string Op, decimal Value, decimal Tolerance)> compares = new();
        foreach ((_, string from) in incoming.GetValueOrDefault(all.Id) ?? new List<(string, string)>())
        {
            (string fromNode, _) = EdgeDef.Split(from);
            if (!nodes.TryGetValue(fromNode, out NodeDef? cmp) || cmp.Type != "cond.compare")
            {
                continue;
            }

            List<(string Port, string From)> cmpInputs = incoming.GetValueOrDefault(cmp.Id) ?? new List<(string, string)>();
            if (cmpInputs.Any(i => i.Port == "b"))
            {
                continue;
            }

            string? source = cmpInputs.FirstOrDefault(i => i.Port == "a").From;
            if (source is null)
            {
                continue;
            }

            NodeParams p = new(cmp.Params, parameters, ResolveTextParameters(doc));
            compares.Add((source, p.Str("op", "gt"), p.Dec("value", 0m), p.Dec("tolerance", 0m)));
        }

        foreach (var group in compares.GroupBy(c => c.Source, StringComparer.Ordinal))
        {
            if (group.Any(eq => eq.Op == "eq" && group.Any(ne => ne.Op == "neq" &&
                ne.Value == eq.Value && ne.Tolerance >= eq.Tolerance)))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.Contradiction,
                    $"Node '{all.Id}' requires {group.Key} to equal and differ from the same value.", all.Id));
                continue;
            }
            decimal? lowerBound = group.Where(c => c.Op is "gt" or "gte").Select(c => (decimal?)c.Value).Max();
            decimal? upperBound = group.Where(c => c.Op is "lt" or "lte").Select(c => (decimal?)c.Value).Min();
            if (lowerBound is { } lo && upperBound is { } hi &&
                (lo > hi || (lo == hi && group.Any(c => c.Value == lo && c.Op is "gt" or "lt"))))
            {
                f.Add(new Finding(FindingLevel.Block, Codes.Contradiction, $"Node '{all.Id}' requires {group.Key} to be above {DocumentJson.FormatDecimal(lo)} and below {DocumentJson.FormatDecimal(hi)} at once; it can never fire.", all.Id, Fix: "Loosen one of the comparisons."));
            }
        }
    }

    // ----- Context -----

    private void Context(StrategyDocument doc, IValidationContext context, List<Finding> f)
    {
        if (!context.ProvidesInstruments)
        {
            f.Add(new Finding(FindingLevel.Info, "CONTEXT_SKIPPED", "Instrument and data checks were skipped: no catalog or cache was supplied."));
            return;
        }

        Dictionary<string, Instrument?> instruments = new(StringComparer.Ordinal);
        foreach (InstrumentRef i in doc.Instruments)
        {
            Instrument? instrument = context.Instrument(MarketKey.Parse(i.MarketKey));
            instruments[i.Ref] = instrument;
            if (instrument is null)
            {
                f.Add(new Finding(FindingLevel.Block, Codes.InstrumentUnknown, $"Instrument {i.MarketKey} is not in the catalog or cache.", Fix: "Fetch instrument definitions for the venue, or check the id."));
            }
        }

        if (instruments.Values.Any(i => i is null))
        {
            return;
        }

        IReadOnlyDictionary<string, decimal> parameters = ResolveParameters(doc, null);
        IReadOnlyDictionary<string, string> texts = ResolveTextParameters(doc);
        var sources = EvaluationPlan.BarSources(doc, parameters, texts);
        Dictionary<string, Instrument> resolved = new(StringComparer.Ordinal);
        var active = doc.Nodes.Where(n => !n.Disabled).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var wired = doc.Edges.Where(e => active.Contains(EdgeDef.Split(e.From).NodeId))
            .Select(e => e.To).ToHashSet(StringComparer.Ordinal);
        Dictionary<string, int> lookbacks = new(StringComparer.Ordinal);
        foreach (NodeDef n in doc.Nodes.Where(n => !n.Disabled))
        {
            NodeParams p = new(n.Params, parameters, texts);
            string? source = sources[n.Id];
            string instrumentRef = p.StrOrNull("instrument") ?? (source is null ? null : doc.CandleSeries(source)?.Instrument) ?? doc.Instruments[0].Ref;
            Instrument instrument = resolved[n.Id] = instruments[instrumentRef]!;
            string series = source ?? doc.CandleSeriesDefinitions[0].Ref;
            int lookback = WarmupPlan.Lookback(_catalog.Find(n.Type)!, p);
            lookbacks[series] = Math.Max(lookbacks.GetValueOrDefault(series), lookback);

            if (n.Type == "level.pinned" && p.Dec("price", 0m) is { } price && price > 0m)
            {
                decimal remainder = price % instrument.PriceIncrement.Value;
                if (remainder != 0m)
                {
                    f.Add(new Finding(FindingLevel.Warning, Codes.Precision, $"Node '{n.Id}' price {DocumentJson.FormatDecimal(price)} is not a multiple of the tick {instrument.PriceIncrement}; it will be rounded.", n.Id));
                }
            }

            if (n.Type == "act.grid")
            {
                decimal size = p.Dec("sizePerLevel", 0.01m);
                if (size < instrument.SizeIncrement.Value || (instrument.MinQuantity is { } minimum && size < minimum.Value))
                {
                    f.Add(new Finding(FindingLevel.Block, Codes.MinQuantity,
                        $"Node '{n.Id}' sizePerLevel is below the minimum for {instrument.Id} ({instrument.MinQuantity ?? instrument.SizeIncrement}).", n.Id));
                }
                else if (size % instrument.SizeIncrement.Value != 0m)
                {
                    f.Add(new Finding(FindingLevel.Block, Codes.Precision,
                        $"Node '{n.Id}' sizePerLevel must be a multiple of {instrument.SizeIncrement} for {instrument.Id}.", n.Id));
                }
            }

            if (n.Type == "risk.sizing" ||
                (n.Type is "act.order" or "act.bracket" or "act.ladder" && !wired.Contains(n.Id + ":quantity")))
            {
                NodeParams sizing = p.Obj("sizing");
                string mode = sizing.Str("mode", "fixed");
                decimal value = sizing.Dec("value", 1m);
                if (mode == "fixed")
                {
                    if (instrument.MinQuantity is { } min && value < min.Value)
                    {
                        f.Add(new Finding(FindingLevel.Block, Codes.MinQuantity, $"Node '{n.Id}' size {DocumentJson.FormatDecimal(value)} is below the instrument minimum {min}.", n.Id));
                    }

                    if (value < instrument.SizeIncrement.Value)
                    {
                        f.Add(new Finding(FindingLevel.Block, Codes.MinQuantity, $"Node '{n.Id}' size {DocumentJson.FormatDecimal(value)} is below the size step {instrument.SizeIncrement}.", n.Id));
                    }
                }
                else if (mode == "notional" && instrument.MinNotional is { } minNotional && value < minNotional.Amount)
                {
                    f.Add(new Finding(FindingLevel.Warning, Codes.MinNotional, $"Node '{n.Id}' notional {DocumentJson.FormatDecimal(value)} is below the instrument minimum {minNotional}.", n.Id));
                }
            }
        }

        ShortOnSpot(doc, resolved, parameters, texts, f);

        foreach (CandleSeriesRef b in doc.CandleSeriesDefinitions)
        {
            InstrumentRef? iref = doc.Instrument(b.Instrument);
            if (iref is null)
            {
                continue;
            }

            CandleSeries candleSeries = ToCandleSeries(b, MarketKey.Parse(iref.MarketKey));
            if (context.DataRange(candleSeries) is { } range && candleSeries.Spec.IsTimeAggregated)
            {
                int warmup = lookbacks.GetValueOrDefault(b.Ref);
                decimal available = (decimal)range.End.Value - range.Start.Value;
                decimal needed = (decimal)warmup * candleSeries.Spec.IntervalNanos;
                if (available < needed)
                {
                    f.Add(new Finding(FindingLevel.Warning, Codes.DataRangeInsufficient, $"Bar type '{b.Ref}' needs {warmup} warm-up bars and one further bar.", Fix: "Fetch more history or shorten the lookbacks."));
                }
            }
        }
    }

    // A spot market holds no short: a sell that opens a position is refused by the venue, and a simulated run that lets
    // it through reports trades the strategy can never make.
    private static void ShortOnSpot(StrategyDocument doc, Dictionary<string, Instrument> resolved, IReadOnlyDictionary<string, decimal> parameters, IReadOnlyDictionary<string, string> texts, List<Finding> f)
    {
        List<(NodeDef Node, NodeParams Params, Instrument Instrument, string Side)> entries = new();
        foreach (NodeDef n in doc.Nodes.Where(n => !n.Disabled && EntryTypes.Contains(n.Type)))
        {
            NodeParams p = new(n.Params, parameters, texts);
            Instrument instrument = resolved[n.Id];
            entries.Add((n, p, instrument, p.Str("side", "buy")));
        }

        foreach ((NodeDef n, NodeParams p, Instrument instrument, string side) in entries)
        {
            if (side != "sell" || instrument.InstrumentClass != InstrumentClass.Spot)
            {
                continue;
            }

            bool opensOnly = n.Type is "act.bracket" or "act.grid" || (n.Type == "act.order" && p.Bool("onlyWhenFlat", true) && !p.Bool("reduceOnly", false));
            bool canHold = entries.Any(e => e.Side == "buy" && e.Instrument.Id == instrument.Id);
            if (opensOnly || !canHold)
            {
                f.Add(new Finding(FindingLevel.Block, Codes.ShortOnSpot, $"Node '{n.Id}' opens a short position on {instrument.Id}, a spot instrument. A spot market cannot be sold short.", n.Id,
                    Fix: "Use a futures or perpetual instrument for a short strategy, or make the entry a buy."));
            }
        }
    }

    // ----- Helpers -----

    /// <summary>The name a <c>{"$param": "name"}</c> reference points at, or null when the value is not a reference.</summary>
    private static string? TextReference(JsonElement value) =>
        DocumentJson.ReadParamValue(value)?.ParameterName;

    /// <summary>Document parameters that carry text: the string and enum ones, by name.</summary>
    public static IReadOnlyDictionary<string, string> ResolveTextParameters(StrategyDocument doc, IReadOnlyDictionary<string, string>? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        foreach (ParameterDef p in doc.Parameters.Where(p => p.Type is "enum" or "string"))
        {
            result[p.Name] = p.Value;
        }

        if (overrides is not null)
        {
            foreach ((string name, string value) in overrides)
            {
                result[name] = value;
            }
        }

        return result;
    }

    public static IReadOnlyDictionary<string, decimal> ResolveParameters(StrategyDocument doc, IReadOnlyDictionary<string, decimal>? overrides)
    {
        Dictionary<string, decimal> result = new(StringComparer.Ordinal);
        foreach (ParameterDef p in doc.Parameters)
        {
            if (TryDec(p.Value, out decimal v))
            {
                result[p.Name] = v;
            }
            else if (p.Type == "bool")
            {
                result[p.Name] = bool.TryParse(p.Value, out bool enabled) && enabled ? 1m : 0m;
            }
        }

        if (overrides is not null)
        {
            foreach ((string name, decimal value) in overrides)
            {
                result[name] = value;
            }
        }

        return result;
    }

    public static CandleSeries ToCandleSeries(CandleSeriesRef reference, MarketKey marketKey)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!Named<SamplingMethod>(reference.Aggregation) || !Named<PriceType>(reference.PriceType) || !Named<CandleOrigin>(reference.Source))
        {
            throw new ArgumentException("Expected a named aggregation, price type and source.", nameof(reference));
        }
        return new CandleSeries(marketKey,
            new SamplingRule(reference.Step, Enum.Parse<SamplingMethod>(reference.Aggregation, true), Enum.Parse<PriceType>(reference.PriceType, true)),
            Enum.Parse<CandleOrigin>(reference.Source, true));
    }

    private static bool TryParseInstrument(string id)
    {
        try
        {
            MarketKey.Parse(id);
            return true;
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            return false;
        }
    }

    private static bool TryDec(string? text, out decimal value) => DocumentJson.TryNumber(text, out value);

    /// <summary>
    /// The provider a document declared for a type, or null where it declared none. Matched on the prefix before the
    /// first dot, which is the whole of what a provider owns.
    /// </summary>
    private static RequirementDef? Requirement(StrategyDocument doc, string type)
    {
        int dot = type.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0)
        {
            return null;
        }

        string prefix = type[..dot];
        return doc.Requires.FirstOrDefault(r => string.Equals(r.Prefix, prefix, StringComparison.Ordinal));
    }
}
