using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Documents.Catalog;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Runtime;

/// <summary>One compiled node: its evaluator, its wiring, and which phase it belongs to.</summary>
public sealed class PlannedNode
{
    public PlannedNode(NodeDef node, NodeTypeDescriptor descriptor, INodeEvaluator evaluator, IReadOnlyDictionary<string, string> inputs, CandleSeries? sourceCandleSeries, string? phaseId)
    {
        Node = node;
        Descriptor = descriptor;
        Evaluator = evaluator;
        Inputs = inputs;
        SourceCandleSeries = sourceCandleSeries;
        PhaseId = phaseId;
    }

    public NodeDef Node { get; }

    public NodeTypeDescriptor Descriptor { get; }

    public INodeEvaluator Evaluator { get; }

    /// <summary>input port → "sourceNode:sourcePort"</summary>
    public IReadOnlyDictionary<string, string> Inputs { get; }

    public CandleSeries? SourceCandleSeries { get; }

    /// <summary>null: always active.</summary>
    public string? PhaseId { get; }

    internal IReadOnlySet<string>? Phases { get; init; }

    internal bool IsActive(string? phase) => Phases is null ? PhaseId is null || PhaseId == phase : phase is not null && Phases.Contains(phase);

    // Samples sourced from slower series remain visible between source closes.
    internal bool SamplesBars => Node.Type is "ind.slope" or "ind.zscore" or "cond.pattern.divergence" or "cond.holdFor";
    internal long? LastSample { get; set; }
    internal Dictionary<string, object?>? Sample { get; set; }
}

/// <summary>
/// The compiled form of a document: nodes in evaluation order, resolved bar types and instruments, phases and transitions.
/// </summary>
public sealed class EvaluationPlan
{
    private EvaluationPlan(IReadOnlyList<PlannedNode> nodes, IReadOnlyDictionary<string, CandleSeries> candleSeriesDefinitions, CandleSeries primaryCandleSeries, MarketKey primaryInstrument, IReadOnlyList<MarketKey> instruments, string? initialPhase, IReadOnlyDictionary<string, IReadOnlyList<TransitionDef>> transitions, IReadOnlyDictionary<string, decimal> parameters, IReadOnlyDictionary<string, string> textParameters)
    {
        TextParameters = textParameters;
        Nodes = nodes;
        CandleSeriesDefinitions = candleSeriesDefinitions;
        PrimaryCandleSeries = primaryCandleSeries;
        PrimaryInstrument = primaryInstrument;
        Instruments = instruments;
        InitialPhase = initialPhase;
        Transitions = transitions;
        Parameters = parameters;
    }

    public IReadOnlyList<PlannedNode> Nodes { get; }

    /// <summary>Document bar type ref → engine bar type.</summary>
    public IReadOnlyDictionary<string, CandleSeries> CandleSeriesDefinitions { get; }

    /// <summary>The bar type whose close triggers a full evaluation (the document's first bar type).</summary>
    public CandleSeries PrimaryCandleSeries { get; }

    public MarketKey PrimaryInstrument { get; }

    public IReadOnlyList<MarketKey> Instruments { get; }

    public string? InitialPhase { get; }

    /// <summary>from phase → transitions</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<TransitionDef>> Transitions { get; }

    public IReadOnlyDictionary<string, decimal> Parameters { get; }

    /// <summary>String and enum document parameters, for params given as <c>{"$param": "name"}</c>.</summary>
    public IReadOnlyDictionary<string, string> TextParameters { get; }

    /// <summary>What starts a frame (R13.7). Quotes and trades also have to be subscribed to for it to happen.</summary>
    public string Evaluation { get; private set; } = EvaluationModes.BarClose;

    /// <summary>Whether a quote of the primary instrument starts a frame.</summary>
    public bool EvaluatesOnQuotes => Evaluation is EvaluationModes.Quote or EvaluationModes.Either;

    /// <summary>Whether a trade of the primary instrument starts a frame.</summary>
    public bool EvaluatesOnTrades => Evaluation is EvaluationModes.Trade or EvaluationModes.Either;

    public bool NeedsQuotes => EvaluatesOnQuotes || Nodes.Any(n => n.Node.Type == "data.quotes");

    public bool NeedsTrades => EvaluatesOnTrades || Nodes.Any(n => n.Node.Type == "data.trades");

    public bool NeedsBook => Nodes.Any(n => n.Node.Type == "data.book");

    public bool NeedsMarkPrice => Nodes.Any(n => n.Node.Type == "data.markPrice");

    public bool NeedsFunding => Nodes.Any(n => n.Node.Type == "data.funding");

    public bool NeedsAnnotations => Nodes.Any(n => n.Descriptor.Kind == NodeKind.Event || n.Node.Type == "risk.noEntryNear");

    // The validator and the runtime must agree on which instrument reaches an order through its inputs.
    internal static Dictionary<string, string?> BarSources(StrategyDocument doc,
        IReadOnlyDictionary<string, decimal> numbers, IReadOnlyDictionary<string, string> texts)
    {
        var nodes = doc.Nodes.Where(n => !n.Disabled).ToDictionary(n => n.Id, StringComparer.Ordinal);
        var upstream = doc.Edges.ToLookup(e => EdgeDef.Split(e.To).NodeId, e => EdgeDef.Split(e.From).NodeId, StringComparer.Ordinal);
        Dictionary<string, string?> sources = new(StringComparer.Ordinal);
        string? Source(string id)
        {
            if (sources.TryGetValue(id, out string? known) || !nodes.TryGetValue(id, out NodeDef? node))
            {
                return known;
            }

            sources[id] = null;
            return sources[id] = node.Type == "data.bars"
                ? new NodeParams(node.Params, numbers, texts).Str("candleSeries", doc.CandleSeriesDefinitions[0].Ref)
                : upstream[id].Select(Source).FirstOrDefault(s => s is not null);
        }

        foreach (string id in nodes.Keys)
        {
            Source(id);
        }

        return sources;
    }

    /// <summary>
    /// A position size with nothing wired into it says nothing about its market: it is the market of the orders its
    /// quantity reaches, directly or through nodes that work on it. Gives the instrument ref of each such node whose
    /// orders agree; the others stay with the first instrument.
    /// </summary>
    internal static Dictionary<string, string> SizingInstruments(StrategyDocument doc, NodeCatalog catalog, IReadOnlyDictionary<string, string?> sources)
    {
        Dictionary<string, NodeDef> nodes = doc.Nodes.Where(n => !n.Disabled).ToDictionary(n => n.Id, StringComparer.Ordinal);
        var edges = doc.Edges.Select(e => (From: EdgeDef.Split(e.From), To: EdgeDef.Split(e.To)))
            .Where(e => nodes.ContainsKey(e.From.NodeId) && nodes.ContainsKey(e.To.NodeId))
            .ToLookup(e => e.From.NodeId, StringComparer.Ordinal);
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        foreach (NodeDef size in nodes.Values.Where(n => n.Type == "risk.sizing" && sources.GetValueOrDefault(n.Id) is null))
        {
            HashSet<string> takers = new(StringComparer.Ordinal);
            HashSet<string> seen = new(StringComparer.Ordinal);
            Queue<(string NodeId, string Port)> reached = new(edges[size.Id].Where(e => e.From.Port == "quantity").Select(e => e.To));
            while (reached.TryDequeue(out var next))
            {
                NodeDef node = nodes[next.NodeId];
                if (catalog.Find(node.Type)?.Kind == NodeKind.Action)
                {
                    // What an action node puts out is its order's doing, not this quantity, so the walk ends here.
                    if (next.Port == "quantity")
                    {
                        takers.Add(sources.GetValueOrDefault(node.Id) is { } series && doc.CandleSeries(series) is { } candles
                            ? candles.Instrument : doc.Instruments[0].Ref);
                    }
                }
                else if (seen.Add(node.Id))
                {
                    foreach (var edge in edges[node.Id])
                    {
                        reached.Enqueue(edge.To);
                    }
                }
            }

            if (takers.Count == 1)
            {
                result[size.Id] = takers.Single();
            }
        }

        return result;
    }

    public static EvaluationPlan Compile(StrategyDocument document, NodeCatalog catalog, IReadOnlyDictionary<string, decimal>? overrides, IStrategyServices services)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(services);

        if (document.Instruments.Count == 0)
        {
            throw new InvalidOperationException($"{Codes.InstrumentMissing}: the plan requires an instrument.");
        }

        if (document.CandleSeriesDefinitions.Count == 0)
        {
            throw new InvalidOperationException($"{Codes.CandleSeriesMissing}: the plan requires a candle series.");
        }

        IReadOnlyDictionary<string, decimal> parameters = DocumentValidator.ResolveParameters(document, overrides);
        IReadOnlyDictionary<string, string> textParameters = DocumentValidator.ResolveTextParameters(document);

        Dictionary<string, MarketKey> instrumentRefs = document.Instruments.ToDictionary(i => i.Ref, i => MarketKey.Parse(i.MarketKey), StringComparer.Ordinal);
        MarketKey primaryInstrument = instrumentRefs[document.Instruments[0].Ref];
        Dictionary<string, CandleSeries> candleSeriesDefinitions = document.CandleSeriesDefinitions.ToDictionary(b => b.Ref, b =>
            instrumentRefs.TryGetValue(b.Instrument, out var market)
                ? DocumentValidator.ToCandleSeries(b, market)
                : throw new InvalidOperationException($"{Codes.CandleSeriesInvalid}: '{b.Ref}' refers to unknown instrument '{b.Instrument}'."), StringComparer.Ordinal);
        CandleSeries primaryCandleSeries = candleSeriesDefinitions[document.CandleSeriesDefinitions[0].Ref];

        List<NodeDef> active = document.Nodes.Where(n => !n.Disabled).ToList();
        Dictionary<string, NodeDef> byId = active.ToDictionary(n => n.Id, StringComparer.Ordinal);

        Dictionary<string, Dictionary<string, string>> inputs = new(StringComparer.Ordinal);
        Dictionary<string, List<string>> outgoing = new(StringComparer.Ordinal);
        Dictionary<string, int> indegree = active.ToDictionary(n => n.Id, _ => 0, StringComparer.Ordinal);
        foreach (EdgeDef e in document.Edges)
        {
            (string from, _) = EdgeDef.Split(e.From);
            (string to, string toPort) = EdgeDef.Split(e.To);
            if (!byId.ContainsKey(from) || !byId.ContainsKey(to))
            {
                continue;
            }

            (inputs.TryGetValue(to, out Dictionary<string, string>? map) ? map : inputs[to] = new Dictionary<string, string>(StringComparer.Ordinal))[toPort] = e.From;
            (outgoing.TryGetValue(from, out List<string>? list) ? list : outgoing[from] = new List<string>()).Add(to);
            indegree[to]++;
        }

        // Kahn's algorithm with a stable tie-break on document order.
        List<string> order = new();
        Dictionary<string, int> position = active.Select((n, i) => (n.Id, i)).ToDictionary(t => t.Id, t => t.i, StringComparer.Ordinal);
        PriorityQueue<string, int> ready = new();
        foreach ((string id, int degree) in indegree)
        {
            if (degree == 0)
            {
                ready.Enqueue(id, position[id]);
            }
        }

        while (ready.Count > 0)
        {
            string id = ready.Dequeue();
            order.Add(id);
            foreach (string next in outgoing.GetValueOrDefault(id) ?? new List<string>())
            {
                if (--indegree[next] == 0)
                {
                    ready.Enqueue(next, position[next]);
                }
            }
        }

        if (order.Count != active.Count)
        {
            throw new InvalidOperationException("The document graph contains a cycle; validate it before running.");
        }

        Dictionary<string, HashSet<string>> phases = new(StringComparer.Ordinal);
        foreach (PhaseDef phase in document.Phases)
        {
            foreach (string nodeId in phase.Nodes)
            {
                if (!phases.TryGetValue(nodeId, out HashSet<string>? set))
                {
                    phases[nodeId] = set = new(StringComparer.Ordinal);
                }

                set.Add(phase.Id);
            }
        }

        var sources = BarSources(document, parameters, textParameters);
        Dictionary<string, string> sizingInstruments = SizingInstruments(document, catalog, sources);
        List<PlannedNode> planned = new();
        foreach (string id in order)
        {
            NodeDef node = byId[id];
            NodeTypeDescriptor descriptor = catalog.Find(node.Type) ?? throw new InvalidOperationException($"Node '{id}' has unknown type '{node.Type}'.");
            NodeParams nodeParams = new(node.Params, parameters, textParameters);
            Dictionary<string, string> nodeInputs = inputs.GetValueOrDefault(id) ?? new Dictionary<string, string>(StringComparer.Ordinal);

            CandleSeries? source = sources[id] is not { } reference ? null
                : candleSeriesDefinitions.TryGetValue(reference, out var series) ? series
                : throw new InvalidOperationException($"{Codes.CandleSeriesInvalid}: node '{id}' refers to unknown series '{reference}'.");

            MarketKey marketKey = (nodeParams.StrOrNull("instrument") ?? sizingInstruments.GetValueOrDefault(id)) is { } iref && instrumentRefs.TryGetValue(iref, out MarketKey resolved)
                ? resolved : source?.MarketKey ?? primaryInstrument;
            Instrument? instrument = services.Cache.Instrument(marketKey);
            NodeBuildContext build = new(document, node, descriptor, nodeParams, instrument, marketKey, source, nodeInputs.Keys.ToHashSet(StringComparer.Ordinal), services);
            INodeEvaluator evaluator = (descriptor.Factory ?? throw new InvalidOperationException($"Node type '{node.Type}' has no runtime."))(build);
            var membership = phases.GetValueOrDefault(id);
            planned.Add(new PlannedNode(node, descriptor, evaluator, nodeInputs, source, membership?.Count == 1 ? membership.Single() : null)
            {
                Phases = membership,
            });
        }

        string? initialPhase = document.Phases.FirstOrDefault(p => p.Initial)?.Id ?? document.Phases.FirstOrDefault()?.Id;
        Dictionary<string, IReadOnlyList<TransitionDef>> transitions = document.Transitions
            .GroupBy(t => t.From, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<TransitionDef>)g.ToList(), StringComparer.Ordinal);

        return new EvaluationPlan(planned, candleSeriesDefinitions, primaryCandleSeries, primaryInstrument, instrumentRefs.Values.Distinct().ToList(), initialPhase, transitions, parameters, textParameters)
        {
            // Whatever the document asked for, as it asked for it. The validator has already refused anything else,
            // and a plan built without one - a test, a host composing by hand - evaluates at the bar close.
            Evaluation = EvaluationModes.All.Contains(document.Evaluation, StringComparer.Ordinal) ? document.Evaluation : EvaluationModes.BarClose,
        };
    }
}
