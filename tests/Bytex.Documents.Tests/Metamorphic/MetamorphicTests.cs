using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Documents.Catalog;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests.Metamorphic;

// Why: nobody can work out by hand what a random strategy should do, so tests are written for the strategies someone
// thought of. But two runs of the same strategy can be compared. Prices ten times as high, with sizes a tenth as large,
// must give the same trades. Changing tomorrow's candles must not change today's orders. Any difference is a defect,
// and nobody had to know the right answer first.
//
// A failure names the seed, the first difference and the smallest document that still shows it.
public sealed class MetamorphicTests
{
    private const int Minutes = 260;
    private const int Seeds = 1_000;
    private const int Workers = 4;
    private const string NeverFaults = "it never faults";
    private static readonly ConditionalWeakTable<Case, DocumentRun> _firstRuns = [];

    public static TheoryData<string> Relations => [.. _relations.Keys.Order(StringComparer.Ordinal)];

    private sealed record Case(int Seed, IReadOnlyList<DrawnNode> Nodes, World World);

    // Each takes a document and says how the second run differs from the first, or null when it does not.
    private static readonly Dictionary<string, Func<Case, string?>> _relations = new(StringComparer.Ordinal)
    {
        [NeverFaults] = c => First(c).Fault,

        ["the account is what the fills and the funding add up to"] = c => First(c).AccountError,

        ["quotes and trades do not count as candles"] = c => First(c).CountError,

        ["the same run twice is the same run"] = c => Difference(First(c), Run(c)),

        ["writing the document to JSON and reading it back changes nothing"] = c => Difference(
            First(c), Run(c, DocumentJson.Deserialize(DocumentJson.Serialize(Build(c))))),

        ["the same candles five weeks later give the same trades"] = c => Difference(First(c), Run(c, daysLater: 35)),

        ["prices ten times as high and sizes a tenth as large give the same trades"] = c => Difference(First(c), Run(c, scale: 10m), decisions: false),

        // A small fixed amount hides at high prices. Here it is a hundred times as large as it was.
        ["prices a hundredth as high and sizes a hundred times as large give the same trades"] = c => Difference(First(c), Run(c, scale: 0.01m), decisions: false),

        ["a node that only writes notes changes no trade"] = c => Difference(First(c), Run(c with { Nodes = WithNotes(c.Nodes) }), decisions: false),

        ["the names of the nodes change no trade"] = c => Difference(First(c), Run(Renamed(c)), decisions: false),

        ["nodes that are switched off change nothing"] = c => Difference(
            First(c), Run(c with { Nodes = [.. c.Nodes.SelectMany(n => new[] { n.Copy() with { Id = $"{n.Id}off", Disabled = true }, n })] })),

        ["nodes of a phase that never comes change no trade"] = c => Difference(First(c), Run(c, WithIdlePhase(Build(c))), decisions: false),

        ["a number kept as a parameter of the document works like the number"] = c => Difference(First(c), Run(c, WithParameters(Build(c)))),

        ["a market that nobody uses changes nothing"] = c => c.World.Other ? null : Difference(First(c), Run(c, others: Candles(c.Seed + 500_009))),

        ["what comes later does not change what was done before"] = c =>
        {
            int now = Now(c.Seed);
            List<Candle> Changed(int seed)
            {
                List<Candle> candles = Candles(seed);
                List<Candle> other = Candles(seed + 1_000_003);
                decimal gap = candles[now - 1].Close - other[now - 1].Close;
                return [.. candles.Take(now), .. other.Skip(now).Select(o => new Candle(o.Open + gap, o.High + gap, o.Low + gap, o.Close + gap, o.Volume))];
            }

            return Difference(First(c), Run(c, candles: Changed(c.Seed), others: c.World.Other ? Changed(OtherSeed(c)) : null), until: now);
        },

        // On the last minute itself the two may differ, because the run that ends there also says goodbye.
        ["stopping the data early does not change what was done before"] = c =>
        {
            int now = Now(c.Seed);
            return Difference(
                First(c),
                Run(c, candles: [.. Candles(c.Seed).Take(now)], others: c.World.Other ? [.. Candles(OtherSeed(c)).Take(now)] : null),
                until: now - 0.001m);
        },
    };

    [Theory]
    [MemberData(nameof(Relations))]
    public void Whatever_the_strategy(string relation)
    {
        Func<Case, string?> differs = _relations[relation];

        // An idle document has next to nothing to compare. Its first run still has to stand up.
        Case? found = Drawn().AsParallel().AsOrdered().WithDegreeOfParallelism(Workers)
            .Where(c => relation == NeverFaults || First(c).Fills.Count > 0)
            .FirstOrDefault(c => differs(c) is not null);
        if (found is not null)
        {
            Case smallest = Smallest(found, c => differs(c) is not null);
            Assert.Fail($"Not true that {relation}.\nSeed {found.Seed}: {differs(smallest)}\n{smallest.World}\n{DocumentJson.Serialize(Build(smallest))}");
        }
    }

    // Without this, a generator that drew nothing but idle documents would pass everything above.
    [Fact]
    public void The_documents_drawn_trade_and_cover_the_catalogue()
    {
        List<Case> traded = [.. Drawn().Where(c => First(c).Fills.Count > 0)];
        int types = traded.SelectMany(c => c.Nodes).Select(n => n.Type).Distinct(StringComparer.Ordinal).Count();
        Assert.True(traded.Count >= 150, $"only {traded.Count} documents traded");
        Assert.True(types >= 70, $"only {types} node types were used in documents that traded");
        foreach ((string what, Func<Case, bool> has) in new (string, Func<Case, bool>)[]
        {
            ("a cash account", c => c.World.Spot),
            ("a cash account that ran out", c => First(c).Decisions.Any(d => d.Text.Replace("_", " ", StringComparison.Ordinal).Contains("insufficient balance", StringComparison.OrdinalIgnoreCase))),
            ("a document evaluated on ticks", c => c.World.Evaluation != EvaluationModes.BarClose),
            ("an order delay", c => c.World.Delay > 0),
            ("a second market", c => c.World.Other),
            ("phases that changed", c => First(c).Decisions.Any(d => d.Text.Contains("phase p1", StringComparison.Ordinal))),
            ("an order sent in pieces", c => c.Nodes.Any(n => n.Params.GetValueOrDefault("work") is not null)),
        })
        {
            int count = traded.Count(has);
            Assert.True(count >= 10, $"only {count} documents traded with {what}");
        }
    }

    private static readonly Lazy<IReadOnlyList<Case>> _drawn = new(() =>
    {
        List<Case> drawn = [.. Enumerable.Range(1, Seeds).Select(seed => (seed, Document: new RandomDocument(seed))).Select(d => new Case(d.seed, d.Document.Nodes, d.Document.World)).Where(IsValid)];
        drawn.AsParallel().WithDegreeOfParallelism(Workers).ForAll(c => First(c));
        return drawn;
    });

    private static IReadOnlyList<Case> Drawn() => _drawn.Value;

    private static StrategyDocument Build(Case c, decimal scale = 1m) => RandomDocument.Build(c.Nodes, c.World, scale);

    /// <summary>The same document with a note on every wire that can trigger one, listed before everything else.</summary>
    private static IReadOnlyList<DrawnNode> WithNotes(IReadOnlyList<DrawnNode> nodes)
    {
        IEnumerable<string> triggers = nodes.SelectMany(n => NodeCatalog.Default.Find(n.Type)!.Outputs
            .Where(o => o.Kind is ValueKind.Pulse or ValueKind.Bool)
            .Select(o => $"{n.Id}:{o.Name}"));
        return [.. triggers.Select((t, i) => new DrawnNode($"note{i}", "act.note", new() { ["message"] = "seen" }, new() { ["trigger"] = t })), .. nodes];
    }

    /// <summary>Names in another order, some longer than others, with a colon in them, as a node's name may have.</summary>
    private static Case Renamed(Case c)
    {
        string Name(string id) => $"{(char)('z' - (int.Parse(id[1..], CultureInfo.InvariantCulture) % 26))}:{id[1..]}";
        string Port(string port) => Name(port[..port.IndexOf(':', StringComparison.Ordinal)]) + port[port.IndexOf(':', StringComparison.Ordinal)..];

        return new Case(
            c.Seed,
            [.. c.Nodes.Select(n => n with { Id = Name(n.Id), Wires = n.Wires.ToDictionary(w => w.Key, w => Port(w.Value)) })],
            c.World.ToSecond is null ? c.World : c.World with { ToSecond = Port(c.World.ToSecond), ToFirst = Port(c.World.ToFirst!) });
    }

    /// <summary>Every node and wire a second time, in a phase that no transition leads to.</summary>
    private static StrategyDocument WithIdlePhase(StrategyDocument document)
    {
        List<NodeDef> idle = [.. document.Nodes.Select(n => n with { Id = "idle" + n.Id })];
        PhaseDef[] phases = document.Phases.Count > 0 ? [.. document.Phases] : [new PhaseDef { Id = "p1", Initial = true }];
        return document with
        {
            Nodes = [.. idle, .. document.Nodes],
            Edges = [.. document.Edges, .. document.Edges.Select(e => new EdgeDef { From = "idle" + e.From, To = "idle" + e.To })],
            Phases = [.. phases, new PhaseDef { Id = "never", Nodes = [.. idle.Select(n => n.Id)] }],
        };
    }

    /// <summary>The same document with a third of its numbers, as many as may be, moved into a parameter of the document.</summary>
    private static StrategyDocument WithParameters(StrategyDocument document)
    {
        const int Most = 32;
        int seen = 0;
        List<ParameterDef> parameters = [];
        JsonNode? Moved(JsonNode? value, ParamSpec? spec)
        {
            switch (value)
            {
                case JsonObject fields:
                    return new JsonObject(fields.Select(f => KeyValuePair.Create(f.Key, Moved(f.Value?.DeepClone(), spec?.Fields?.FirstOrDefault(s => s.Name == f.Key)))));
                case JsonValue when spec?.Type is ParamType.Decimal or ParamType.Int && seen++ % 3 == 0 && parameters.Count < Most:
                    parameters.Add(new ParameterDef { Name = $"p{parameters.Count}", Type = spec.Type == ParamType.Int ? "int" : "decimal", Value = value.ToString() });
                    return new JsonObject { ["$param"] = parameters[^1].Name };
                default:
                    return value;
            }
        }

        List<NodeDef> nodes = [];
        foreach (NodeDef n in document.Nodes)
        {
            IReadOnlyList<ParamSpec> specs = NodeCatalog.Default.Find(n.Type)!.Params;
            ParamSpec all = new() { Name = n.Id, Type = ParamType.Object, Fields = specs };
            nodes.Add(n.Params is { } p ? n with { Params = JsonSerializer.SerializeToElement(Moved(JsonNode.Parse(p.GetRawText()), all)) } : n);
        }

        return document with { Nodes = nodes, Parameters = parameters };
    }

    private static bool IsValid(Case c) => new DocumentValidator().Validate(Build(c)).IsValid;

    private static int OtherSeed(Case c) => c.Seed + 500_009;

    private static List<Candle> Candles(int seed) => DocumentRun.Candles(seed, Minutes);

    private static int Now(int seed) => 120 + (seed % 100);

    private static BarExecutionMode Mode(int seed) => (seed % 4) switch
    {
        0 => BarExecutionMode.CloseOnly,
        1 => BarExecutionMode.TickSizePath,
        _ => BarExecutionMode.OhlcPath,
    };

    private static DocumentRun First(Case c) => _firstRuns.GetValue(c, run => Run(run));

    private static DocumentRun Run(
        Case c, StrategyDocument? document = null, IReadOnlyList<Candle>? candles = null, IReadOnlyList<Candle>? others = null, decimal scale = 1m, int daysLater = 0) =>
        DocumentRun.Of(document ?? Build(c, scale), c.World, candles ?? Candles(c.Seed), others ?? (c.World.Other ? Candles(OtherSeed(c)) : null), Mode(c.Seed), scale, daysLater);

    private static string? Difference(DocumentRun first, DocumentRun second, decimal until = decimal.MaxValue, bool decisions = true) =>
        Difference("fill", first.Fills, second.Fills, until)
        ?? (until == decimal.MaxValue ? Difference("order", first.Orders, second.Orders, until) : null)
        ?? (decisions ? Difference("decision", first.Decisions, second.Decisions, until) : null);

    private static string? Difference(string what, List<(decimal Minute, string Text)> first, List<(decimal Minute, string Text)> second, decimal until)
    {
        List<(decimal Minute, string Text)> a = [.. first.Where(e => e.Minute <= until)];
        List<(decimal Minute, string Text)> b = [.. second.Where(e => e.Minute <= until)];
        for (int i = 0; i < Math.Max(a.Count, b.Count); i++)
        {
            if (i >= a.Count || i >= b.Count || a[i] != b[i])
            {
                return $"{what} {i + 1} is {(i < a.Count ? a[i] : "missing")} in the first run and {(i < b.Count ? b[i] : "missing")} in the second";
            }
        }

        return null;
    }

    /// <summary>Takes away nodes, wires and conditions of the market for as long as the document stays valid and still fails.</summary>
    private static Case Smallest(Case found, Func<Case, bool> fails)
    {
        IEnumerable<Case> Smaller(Case whole)
        {
            foreach (World world in whole.World.Simpler())
            {
                yield return whole with { World = world };
            }

            foreach (DrawnNode gone in whole.Nodes.Reverse())
            {
                List<DrawnNode> rest = [.. whole.Nodes.Where(n => n != gone).Select(n => n.Copy())];
                foreach (DrawnNode n in rest)
                {
                    foreach (string wire in n.Wires.Where(w => w.Value.StartsWith(gone.Id + ":", StringComparison.Ordinal)).Select(w => w.Key).ToList())
                    {
                        n.Wires.Remove(wire);
                    }
                }

                yield return whole with { Nodes = rest };
            }

            foreach ((int at, string wire) in whole.Nodes.SelectMany((n, i) => n.Wires.Keys.Select(w => (i, w))))
            {
                List<DrawnNode> rest = [.. whole.Nodes.Select(n => n.Copy())];
                rest[at].Wires.Remove(wire);
                yield return whole with { Nodes = rest };
            }
        }

        while (Smaller(found).FirstOrDefault(c => IsValid(c) && fails(c)) is { } smaller)
        {
            found = smaller;
        }

        return found;
    }
}
