using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Catalog;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Runtime;

/// <summary>
/// How far one bar type is into its warm-up. <see cref="Received"/> counts every closed bar the strategy has evaluated on
/// this bar type, historical and live, so with a short history it goes on counting bar by bar until <see cref="Done"/>.
/// </summary>
public sealed record WarmupState(CandleSeries CandleSeries, int Needed, int Received, int FromHistory, bool Done, UnixNanos? First, UnixNanos? Last);

/// <summary>One condition node as the last frame left it: what it answered and what it looked at.</summary>
/// <param name="NodeId">The node's id in the document.</param>
/// <param name="Type">The catalog type, for example <c>cond.compare</c>.</param>
/// <param name="Label">The label the user gave the node, if any.</param>
/// <param name="Output">The node's <c>out</c> port; null when the node produced nothing this frame (not ready yet).</param>
/// <param name="Inputs">Every connected input port that carried a value this frame, as invariant text.</param>
/// <param name="Params">The node's scalar parameters with document parameters resolved, as invariant text.</param>
public sealed record ConditionSnapshot(string NodeId, string Type, string? Label, bool? Output, IReadOnlyDictionary<string, string> Inputs, IReadOnlyDictionary<string, string> Params);

/// <summary>The condition nodes that are active in the phase the strategy is in after a frame, in evaluation order.</summary>
public sealed record FrameSnapshot(long Index, UnixNanos BarTs, string? Phase, IReadOnlyList<ConditionSnapshot> Conditions, IReadOnlyDictionary<string, string> Values);

/// <summary>
/// What a document strategy tells a monitor about itself: plain values only, so it serializes the same everywhere.
/// Times are nanoseconds since the Unix epoch.
/// </summary>
public sealed record DocumentMonitorView(
    string MarketKey,
    string CandleSeries,
    long BarIntervalSeconds,
    long? LastBarTs,
    string? Phase,
    long BarIndex,
    bool WarmupPending,
    bool WarmedUp,
    IReadOnlyList<DocumentMonitorWarmup> Warmup,
    DocumentMonitorFrame? Frame,

    // Every bar the warm-up replayed and what the nodes produced on it, oldest first - see
    // DocumentMonitorWarmupPoint for why these are the engine's own numbers rather than recomputed ones.
    IReadOnlyList<DocumentMonitorWarmupPoint> WarmupSeries);

public sealed record DocumentMonitorWarmup(string CandleSeries, int Needed, int Received, int FromHistory, bool Done, long? First, long? Last);

/// <summary>
/// One bar of the warm-up and what every node produced on it, keyed <c>nodeId:port</c> as invariant text.
///
/// <para>
/// This is what lets a chart draw an indicator back over the history the node warmed on, instead of starting the
/// line where the node started. Recomputing it outside the engine would not do: a second implementation cannot
/// verify the first - if the two agreed it would prove nothing, and if they disagreed nobody could say which was
/// right. These are the engine's own numbers.
/// </para>
/// </summary>
public sealed record DocumentMonitorWarmupPoint(long BarTs, IReadOnlyDictionary<string, string> Values);

/// <summary>
/// The last evaluated bar. <paramref name="Values"/> is every node output on it, keyed <c>nodeId:port</c> and
/// rendered as invariant text - the same thing a run in this process reads from <c>LastValues</c>, so a node
/// watched over the control channel is not told less than one watched in process. It is what a chart needs to draw
/// the indicator a condition is waiting on, rather than recomputing it and proving nothing.
/// </summary>
public sealed record DocumentMonitorFrame(long Index, long BarTs, string? Phase, IReadOnlyList<ConditionSnapshot> Conditions, IReadOnlyDictionary<string, string> Values);

internal static class WarmupPlan
{
    // Count complete inputs before the evaluation bar. Match multi-window indicators' readiness.
    internal static int Lookback(NodeTypeDescriptor descriptor, NodeParams p)
    {
        int Read(string name)
        {
            string? text = descriptor.Params.FirstOrDefault(s => s.Name == name && s.Type == ParamType.Int)?.Default;
            int fallback = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;
            decimal raw = p.Dec(name, fallback);
            return raw is > 0 and < 1_000_000m ? (int)Math.Round(raw) : 0;
        }

        int period = Read("period");
        return descriptor.Type switch
        {
            "ind.ichimoku" => Math.Max(Read("conversion"), Math.Max(Read("base"), Read("spanB"))) + Read("base"),
            "ind.macd" => Math.Max(Read("slow"), Math.Max(Read("fast"), Read("signal"))),
            "ind.keltner" => Math.Max(period, Read("atrPeriod")),
            "ind.stoch" => Read("k") + Read("d") - 1,
            "ind.hma" => period + (int)Math.Sqrt(period) - 1,
            "ind.adx" => 2 * period,
            "level.swing" => 2 * Read("strength") + 1,
            "level.prevBar" => Read("back"),
            _ => Math.Max(period, Math.Max(Read("lookback"), Read("bars"))),
        };
    }

    /// <summary>Exponential averages keep moving well past their period; three times the need lets them settle.</summary>
    private const int ConvergenceFactor = 3;

    public const int MaxRequest = 1000;

    public static Dictionary<CandleSeries, int> Needed(EvaluationPlan plan)
    {
        Dictionary<CandleSeries, int> needed = plan.CandleSeriesDefinitions.Values.Distinct().ToDictionary(b => b, _ => 0);
        // Every series that reaches a node through any of its inputs. SourceCandleSeries names only the first of them.
        Dictionary<string, HashSet<CandleSeries>> reads = new(StringComparer.Ordinal);
        foreach (PlannedNode node in plan.Nodes)
        {
            NodeParams p = new(node.Node.Params, plan.Parameters, plan.TextParameters);
            CandleSeries candleSeries = node.SourceCandleSeries ?? plan.PrimaryCandleSeries;
            int lookback = Lookback(node.Descriptor, p);
            needed[candleSeries] = Math.Max(needed.GetValueOrDefault(candleSeries), lookback);

            HashSet<CandleSeries> upstream = [];
            foreach (string input in node.Inputs.Values)
            {
                if (reads.TryGetValue(EdgeDef.Split(input).NodeId, out HashSet<CandleSeries>? fed)) { upstream.UnionWith(fed); }
            }

            if (upstream.Count == 0 && node.SourceCandleSeries is { } own) { upstream.Add(own); }
            reads[node.Node.Id] = upstream;

            // The window is as long on every other series the node combines: the same span of time, in that series' bars.
            foreach (CandleSeries other in upstream.Where(other => other != candleSeries && lookback > 0))
            {
                needed[other] = Math.Max(needed.GetValueOrDefault(other), Covering(lookback, candleSeries, other));
            }

            // A sampled node consumes a source close only at the next primary evaluation.
            CandleSeries primary = plan.PrimaryCandleSeries;
            if (node.SamplesBars && lookback > 0 && primary.Spec.IsTimeAggregated && candleSeries.Spec.IsTimeAggregated
                && primary.Spec.IntervalNanos > 0 && candleSeries.Spec.IntervalNanos > primary.Spec.IntervalNanos)
            {
                decimal span = (decimal)lookback * candleSeries.Spec.IntervalNanos / primary.Spec.IntervalNanos;
                needed[primary] = Math.Max(needed[primary], (int)Math.Min(int.MaxValue - 1m, decimal.Ceiling(span)));
            }
        }

        // Conditions are primed on primary frames and read the latest close of every series, so once anything is warmed
        // the primary and each series a node reads have to be replayed too.
        bool warming = needed.Values.Any(bars => bars > 0);
        HashSet<CandleSeries> replayed = [plan.PrimaryCandleSeries, .. reads.Values.SelectMany(series => series)];
        foreach (CandleSeries candleSeries in needed.Keys.ToList())
        {
            int bars = warming && replayed.Contains(candleSeries) ? Math.Max(1, needed[candleSeries]) : needed[candleSeries];
            needed[candleSeries] = bars == 0 ? 0 : bars + 1;
        }

        return needed;
    }

    private static int Covering(int lookback, CandleSeries source, CandleSeries other)
    {
        if (!source.Spec.IsTimeAggregated || !other.Spec.IsTimeAggregated
            || source.Spec.IntervalNanos <= 0 || other.Spec.IntervalNanos <= 0)
        {
            return lookback;
        }

        decimal bars = decimal.Ceiling((decimal)lookback * source.Spec.IntervalNanos / other.Spec.IntervalNanos);
        return (int)Math.Min(bars, Math.Max(lookback, MaxRequest));
    }

    public static int RequestSize(int needed) => needed > MaxRequest ? needed : Math.Min(MaxRequest, needed * ConvergenceFactor);

    /// <summary>
    /// The <c>end</c> of the history request. The last bar wanted is the one that closed at the latest boundary before
    /// <paramref name="now"/>, or, when a live bar is already waiting, the one before that bar. Venues read <c>end</c> against
    /// a candle's open time, so a millisecond before that close takes the wanted candle and leaves out the next one: the
    /// forming candle, or the live bar that is about to be replayed.
    /// </summary>
    public static UnixNanos RequestEnd(CandleSeries candleSeries, UnixNanos now, Bar? firstLive)
    {
        long interval = candleSeries.Spec.IsTimeAggregated ? candleSeries.Spec.IntervalNanos : 0L;
        if (interval <= 0)
        {
            return now;
        }

        long cutoff = firstLive is { } live ? Math.Min(now.Value, live.EventTime.Value - 1) : now.Value;
        if (cutoff <= 0)
        {
            return default;
        }

        long lastClose;
        if (candleSeries.Spec.Aggregation == SamplingMethod.Month)
        {
            DateTimeOffset time = new UnixNanos(cutoff).ToDateTimeOffset();
            int months = (time.Year - 1970) * 12 + time.Month - 1;
            lastClose = UnixNanos.FromDateTimeOffset(DateTimeOffset.UnixEpoch.AddMonths(months - months % candleSeries.Spec.Step)).Value;
        }
        else
        {
            // Unix epoch is Thursday. Use the first Monday as the weekly origin.
            long origin = candleSeries.Spec.Aggregation == SamplingMethod.Week ? 4 * UnixNanos.NanosPerDay : 0L;
            lastClose = cutoff < origin ? 0L : (cutoff - origin) / interval * interval + origin;
        }

        return new UnixNanos(Math.Max(0, lastClose - 1_000_000L));
    }

    public static string Text(object? value) => value switch
    {
        null => string.Empty,
        bool b => b ? "true" : "false",
        decimal d => d.ToString("0.############################", CultureInfo.InvariantCulture),
        Price p => p.Value.ToString("0.############################", CultureInfo.InvariantCulture),
        Quantity q => q.Value.ToString("0.############################", CultureInfo.InvariantCulture),
        Bar bar => bar.Close.Value.ToString("0.############################", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    public static IReadOnlyDictionary<string, string> ScalarParams(PlannedNode node, IReadOnlyDictionary<string, decimal> parameters)
    {
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        if (node.Node.Params is not { ValueKind: JsonValueKind.Object } root)
        {
            return result;
        }

        foreach (JsonProperty property in root.EnumerateObject())
        {
            switch (property.Value.ValueKind)
            {
                case JsonValueKind.String:
                    result[property.Name] = property.Value.GetString()!;
                    break;
                case JsonValueKind.Number:
                    result[property.Name] = property.Value.GetDecimal().ToString("0.############################", CultureInfo.InvariantCulture);
                    break;
                case JsonValueKind.True or JsonValueKind.False:
                    result[property.Name] = property.Value.GetBoolean() ? "true" : "false";
                    break;
                case JsonValueKind.Object when property.Value.TryGetProperty("$param", out JsonElement name) && name.ValueKind == JsonValueKind.String
                    && parameters.TryGetValue(name.GetString()!, out decimal resolved):
                    result[property.Name] = resolved.ToString("0.############################", CultureInfo.InvariantCulture);
                    break;
                default:
                    break;
            }
        }

        return result;
    }

    public static FrameSnapshot Snapshot(EvaluationPlan plan, Frame frame, string? phase)
    {
        List<ConditionSnapshot> conditions = new();
        foreach (PlannedNode node in plan.Nodes)
        {
            if (node.Descriptor.Kind != NodeKind.Condition || !node.IsActive(phase))
            {
                continue;
            }

            // The monitor has always shown a cold comparison as not met. The evaluation frame
            // retains the missing value, so a downstream negation cannot turn it into an entry.
            bool? output = frame.TryGet(node.Node.Id + ":out", out object? o)
                ? o is null && node.Node.Type == "cond.compare" ? false : o as bool?
                : null;
            Dictionary<string, string> inputs = new(StringComparer.Ordinal);
            foreach ((string port, string source) in node.Inputs)
            {
                if (frame.TryGet(source, out object? value) && value is not null)
                {
                    inputs[port] = Text(value);
                }
            }

            conditions.Add(new ConditionSnapshot(node.Node.Id, node.Node.Type, node.Node.Label, output, inputs, ScalarParams(node, plan.Parameters)));
        }

        // Every node's output, not only the conditions': a chart draws the indicator, and the condition tells it
        // what to look at. Text, because this crosses a wire and a decimal must not become a double on the way.
        Dictionary<string, string> values = new(StringComparer.Ordinal);
        foreach ((string key, object? value) in frame.Values)
        {
            if (value is not null)
            {
                values[key] = Text(value);
            }
        }

        return new FrameSnapshot(frame.Index, frame.Bar.EventTime, phase, conditions, values);
    }
}
