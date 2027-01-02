using System.Text.Json;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;

namespace SessionRepair;

public readonly record struct Quarter(decimal High, decimal Low, decimal Close);
public readonly record struct Pulses(bool Breakout, bool Pullback, bool Alignment);

/// <summary>UTC 15m inputs. Each output has its own pending order and refractory period.</summary>
public sealed class TrendState
{
    public DateTime Last { get; set; }
    public List<Quarter> Window { get; set; } = [];
    public Pulses Pending { get; set; }
    public DateTime BreakUntil { get; set; }
    public DateTime PullUntil { get; set; }
    public DateTime AlignUntil { get; set; }

    public Pulses Step(DateTime end, Quarter bar)
    {
        if (end <= Last)
        {
            return default;
        }
        if (end.Ticks % TimeSpan.FromMinutes(15).Ticks != 0)
        {
            throw new ArgumentException("Expected an aligned UTC 15m close", nameof(end));
        }
        if (end != Last.AddMinutes(15) || Last.Year != end.Year)
        {
            Window.Clear();
            Pending = default;
        }
        Last = end;
        var due = Pending;
        Pending = default;
        Window.Add(bar);
        if (Window.Count > 304)
        {
            Window.RemoveAt(0);
        }
        int lag = end.Hour % 4 * 4;
        DateTime expiry = end.AddMinutes(15).AddHours(48);
        if (end.Minute != 0 || Window.Count < 288 + lag || expiry.Year != end.Year)
        {
            return due;
        }

        var match = Detect(lag);
        Pending = new(match.Breakout && end > BreakUntil,
            match.Pullback && end > PullUntil, match.Alignment && end > AlignUntil);
        if (Pending.Breakout)
        {
            BreakUntil = expiry;
        }
        if (Pending.Pullback)
        {
            PullUntil = expiry;
        }
        if (Pending.Alignment)
        {
            AlignUntil = expiry;
        }
        return due;
    }

    private Pulses Detect(int lag)
    {
        decimal Highest(int bars) => Window.SkipLast(4).TakeLast(bars).Max(b => b.High);
        decimal Range(int bars) => Highest(bars) - Window.SkipLast(4).TakeLast(bars).Min(b => b.Low);
        decimal Sum(int count, int stride, int offset) =>
            Enumerable.Range(0, count).Sum(i => Window[^(1 + offset + stride * i)].Close);

        decimal close = Window[^1].Close;
        decimal wide = Range(192);
        bool tight = wide > 0m && Range(48) * 2 <= wide;
        bool up = Sum(6, 16, lag) * 3 > Sum(18, 16, lag);
        return new(tight && close > Highest(96),
            up && Window[^5].Close * 12 <= Sum(12, 4, 4) && close * 12 > Sum(12, 4, 0),
            up && close > Highest(24) && close > Window[^2].High);
    }
}

internal sealed class TrendNode : INodeEvaluator, IStatefulNode
{
    public static NodeTypeDescriptor Descriptor { get; } = new()
    {
        Type = "sessionrepair.trend",
        Kind = NodeKind.Custom,
        DisplayName = "Longer horizon signals",
        FaceTemplate = "UTC hourly decisions, next 15m close",
        Description = "Completed candles only. Use one output per backtest.",
        Inputs = [new PortSpec("price", ValueKind.Price, Required: true)],
        Outputs = [new PortSpec("breakout", ValueKind.Bool), new PortSpec("pullback", ValueKind.Bool),
                   new PortSpec("alignment", ValueKind.Bool)],
        Factory = _ => new TrendNode(),
    };

    private TrendState _state = new();

    public void Evaluate(EvalContext ctx)
    {
        var bar = ctx.Bar;
        var pulse = ctx.IsBarClose && ctx.Dec("price") is { } close
            ? _state.Step(bar.EventTime.ToDateTimeUtc(), new Quarter(bar.High.Value, bar.Low.Value, close))
            : default;
        ctx.Set("breakout", pulse.Breakout);
        ctx.Set("pullback", pulse.Pullback);
        ctx.Set("alignment", pulse.Alignment);
    }

    public JsonElement SaveState() => JsonSerializer.SerializeToElement(_state);

    public void LoadState(JsonElement state)
    {
        var saved = state.Deserialize<TrendState>();
        if (saved?.Window is null || saved.Window.Count > 304)
        {
            throw new JsonException("Invalid trend history");
        }
        _state = saved;
    }
}
