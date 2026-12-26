using System.Runtime.CompilerServices;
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
    private static readonly ConditionalWeakTable<IReadOnlyList<DrawnNode>, DocumentRun> _firstRuns = [];

    public static TheoryData<string> Relations => [.. _relations.Keys.Order(StringComparer.Ordinal)];

    // Each takes a document and says how the second run differs from the first, or null when it does not.
    private static readonly Dictionary<string, Func<IReadOnlyList<DrawnNode>, int, string?>> _relations = new(StringComparer.Ordinal)
    {
        [NeverFaults] = (nodes, seed) => First(nodes, seed).Faulted ? "the strategy faulted" : null,

        ["the account is what the fills and the funding add up to"] = (nodes, seed) =>
        {
            DocumentRun run = First(nodes, seed);
            return run.Position.Reported != run.Position.FromFills ? $"position {run.Position}"
                : Math.Abs(run.Worth.Reported - run.Worth.FromFills) > 0.000001m * (1 + run.Fills.Count) ? $"worth {run.Worth}"
                : null;
        },

        ["the same run twice is the same run"] = (nodes, seed) => Difference(First(nodes, seed), Run(nodes, seed)),

        ["writing the document to JSON and reading it back changes nothing"] = (nodes, seed) => Difference(
            First(nodes, seed),
            DocumentRun.Of(DocumentJson.Deserialize(DocumentJson.Serialize(RandomDocument.Build(nodes))), Candles(seed), Mode(seed))),

        ["the same candles five weeks later give the same trades"] = (nodes, seed) => Difference(First(nodes, seed), Run(nodes, seed, daysLater: 35)),

        ["prices ten times as high and sizes a tenth as large give the same trades"] = (nodes, seed) => Difference(First(nodes, seed), Run(nodes, seed, scale: 10m), decisions: false),

        ["a node that only writes notes changes no trade"] = (nodes, seed) => Difference(First(nodes, seed), Run(WithNotes(nodes), seed), decisions: false),

        ["what comes later does not change what was done before"] = (nodes, seed) =>
        {
            int now = Now(seed);
            List<Candle> candles = Candles(seed);
            List<Candle> other = DocumentRun.Candles(seed + 1_000_003, Minutes);
            decimal gap = candles[now - 1].Close - other[now - 1].Close;
            IEnumerable<Candle> future = other.Skip(now).Select(c => new Candle(c.Open + gap, c.High + gap, c.Low + gap, c.Close + gap, c.Volume));
            return Difference(First(nodes, seed), DocumentRun.Of(RandomDocument.Build(nodes), [.. candles.Take(now), .. future], Mode(seed)), until: now);
        },

        // On the last minute itself the two may differ, because the run that ends there also says goodbye.
        ["stopping the data early does not change what was done before"] = (nodes, seed) => Difference(
            First(nodes, seed),
            DocumentRun.Of(RandomDocument.Build(nodes), [.. Candles(seed).Take(Now(seed))], Mode(seed)),
            until: Now(seed) - 0.001m),
    };

    [Theory]
    [MemberData(nameof(Relations))]
    public void Whatever_the_strategy(string relation)
    {
        Func<IReadOnlyList<DrawnNode>, int, string?> differs = _relations[relation];

        // An idle document has next to nothing to compare. Its first run still has to stand up.
        (int seed, IReadOnlyList<DrawnNode>? nodes) = Drawn().AsParallel().AsOrdered().WithDegreeOfParallelism(Workers)
            .Where(d => relation == NeverFaults || First(d.Nodes, d.Seed).Fills.Count > 0)
            .FirstOrDefault(d => differs(d.Nodes, d.Seed) is not null);
        if (nodes is not null)
        {
            IReadOnlyList<DrawnNode> smallest = Smallest(nodes, n => differs(n, seed) is not null);
            Assert.Fail($"Not true that {relation}.\nSeed {seed}: {differs(smallest, seed)}\n{DocumentJson.Serialize(RandomDocument.Build(smallest))}");
        }
    }

    // Without this, a generator that drew nothing but idle documents would pass everything above.
    [Fact]
    public void The_documents_drawn_trade_and_cover_the_catalogue()
    {
        List<(int Seed, IReadOnlyList<DrawnNode> Nodes)> traded = [.. Drawn().Where(d => First(d.Nodes, d.Seed).Fills.Count > 0)];
        int types = traded.SelectMany(d => d.Nodes).Select(n => n.Type).Distinct(StringComparer.Ordinal).Count();
        Assert.True(traded.Count >= 150, $"only {traded.Count} documents traded");
        Assert.True(types >= 70, $"only {types} node types were used in documents that traded");
    }

    private static readonly Lazy<IReadOnlyList<(int Seed, IReadOnlyList<DrawnNode> Nodes)>> _drawn = new(() =>
    {
        List<(int Seed, IReadOnlyList<DrawnNode> Nodes)> drawn = [.. Enumerable.Range(1, Seeds).Select(seed => (seed, new RandomDocument(seed).Nodes)).Where(d => IsValid(d.Nodes))];
        drawn.AsParallel().WithDegreeOfParallelism(Workers).ForAll(d => First(d.Nodes, d.Seed));
        return drawn;
    });

    private static IReadOnlyList<(int Seed, IReadOnlyList<DrawnNode> Nodes)> Drawn() => _drawn.Value;

    /// <summary>The same document with a note on every wire that can trigger one, listed before everything else.</summary>
    private static IReadOnlyList<DrawnNode> WithNotes(IReadOnlyList<DrawnNode> nodes)
    {
        IEnumerable<string> triggers = nodes.SelectMany(n => NodeCatalog.Default.Find(n.Type)!.Outputs
            .Where(o => o.Kind is ValueKind.Pulse or ValueKind.Bool)
            .Select(o => $"{n.Id}:{o.Name}"));
        return [.. triggers.Select((t, i) => new DrawnNode($"note{i}", "act.note", new() { ["message"] = "seen" }, new() { ["trigger"] = t })), .. nodes];
    }

    private static bool IsValid(IReadOnlyList<DrawnNode> nodes) => new DocumentValidator().Validate(RandomDocument.Build(nodes)).IsValid;

    private static List<Candle> Candles(int seed) => DocumentRun.Candles(seed, Minutes);

    private static int Now(int seed) => 120 + (seed % 100);

    private static BarExecutionMode Mode(int seed) => (seed % 4) switch
    {
        0 => BarExecutionMode.CloseOnly,
        1 => BarExecutionMode.TickSizePath,
        _ => BarExecutionMode.OhlcPath,
    };

    private static DocumentRun First(IReadOnlyList<DrawnNode> nodes, int seed) => _firstRuns.GetValue(nodes, n => Run(n, seed));

    private static DocumentRun Run(IReadOnlyList<DrawnNode> nodes, int seed, decimal scale = 1m, int daysLater = 0) =>
        DocumentRun.Of(RandomDocument.Build(nodes, scale), Candles(seed), Mode(seed), scale, daysLater);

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

    /// <summary>Takes away nodes and wires for as long as the document stays valid and still fails.</summary>
    private static IReadOnlyList<DrawnNode> Smallest(IReadOnlyList<DrawnNode> nodes, Func<IReadOnlyList<DrawnNode>, bool> fails)
    {
        IEnumerable<IReadOnlyList<DrawnNode>> Smaller(IReadOnlyList<DrawnNode> from)
        {
            foreach (DrawnNode gone in from.Reverse())
            {
                List<DrawnNode> rest = [.. from.Where(n => n != gone).Select(n => n.Copy())];
                foreach (DrawnNode n in rest)
                {
                    foreach (string wire in n.Wires.Where(w => w.Value.StartsWith(gone.Id + ":", StringComparison.Ordinal)).Select(w => w.Key).ToList())
                    {
                        n.Wires.Remove(wire);
                    }
                }

                yield return rest;
            }

            foreach ((int at, string wire) in from.SelectMany((n, i) => n.Wires.Keys.Select(w => (i, w))))
            {
                List<DrawnNode> rest = [.. from.Select(n => n.Copy())];
                rest[at].Wires.Remove(wire);
                yield return rest;
            }
        }

        while (Smaller(nodes).FirstOrDefault(n => IsValid(n) && fails(n)) is { } smaller)
        {
            nodes = smaller;
        }

        return nodes;
    }
}
