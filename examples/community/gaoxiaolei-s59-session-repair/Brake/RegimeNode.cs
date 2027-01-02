using System.Globalization;
using System.Text.Json;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;

namespace SessionRepair;

public readonly record struct Admission(bool Baseline, bool Ready, bool Trend);

/// <summary>Classify a delayed 15m pulse with UTC days closed at the decision, before entry.</summary>
public sealed class RegimeState
{
    public DateTime Last { get; set; }
    public int Count { get; set; }
    public List<decimal> Closes { get; set; } = [];

    public Admission Step(DateTime end, decimal close, bool pulse, int lastMonth = 12, string? history = null)
    {
        if (end <= Last)
        {
            return default;
        }
        if (end.Ticks % TimeSpan.FromMinutes(15).Ticks != 0 || close <= 0m)
        {
            throw new ArgumentException("Expected an aligned 15m bar with a positive close");
        }
        var day = end.AddTicks(-1).Date;
        bool continuous = end == Last.AddMinutes(15);
        if (!continuous || Last.AddTicks(-1).Year != day.Year)
        {
            Count = 0;
            Closes.Clear();
        }
        if (Last == default && !string.IsNullOrEmpty(history))
        {
            var fields = history.Split('|');
            if (fields.Length != 32 || day.DayOfYear != 1 || end != day.AddMinutes(15) ||
                fields[0] != day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            {
                throw new ArgumentException("December history must end at the start of the block", nameof(history));
            }
            var initial = fields.Skip(1).Select(x =>
                decimal.Parse(x, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)).ToList();
            if (initial.Any(x => x <= 0m))
            {
                throw new ArgumentException("Nonpositive prior close", nameof(history));
            }
            Closes = initial;
        }
        if (end == day.AddMinutes(15))
        {
            Count = 0;
        }

        // Read the prior bar's information before accepting the new close.
        var limit = new DateTime(day.Year, lastMonth, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1);
        bool baseline = pulse && continuous && end.Minute == 15 && end.AddHours(48) < limit;
        bool ready = baseline && Closes.Count == 31;
        bool trend = ready && Closes[^1] > Closes[0] && Closes[^1] * 30 > Closes.Skip(1).Sum();

        Last = end;
        Count++;
        if (end.TimeOfDay == TimeSpan.Zero)
        {
            if (Count == 96)
            {
                if (Closes.Count == 31)
                {
                    Closes.RemoveAt(0);
                }
                Closes.Add(close);
            }
            else
            {
                Closes.Clear();
            }
            Count = 0;
        }
        return new(baseline, ready, trend);
    }
}

internal sealed class RegimeNode(int lastMonth, string? history) : INodeEvaluator, IStatefulNode
{
    public static NodeTypeDescriptor Descriptor { get; } = new()
    {
        Type = "sessionrepair.regime",
        Kind = NodeKind.Custom,
        DisplayName = "Daily trend at decision time",
        FaceTemplate = "Require a close above a rising 30-day average",
        Description = "Filter the alignment pulse. The final month bounds the simulation.",
        Inputs = [new PortSpec("price", ValueKind.Price, Required: true),
                  new PortSpec("pulse", ValueKind.Bool, Required: true)],
        Outputs = [new PortSpec("baseline", ValueKind.Bool), new PortSpec("ready", ValueKind.Bool),
                   new PortSpec("trend", ValueKind.Bool)],
        Params = [new ParamSpec { Name = "lastMonth", Type = ParamType.Int, Default = "12",
                                  Min = "1", Max = "12", Label = "Final month in block" },
                  new ParamSpec { Name = "history", Type = ParamType.String,
                                  Label = "Optional block date and December closes" }],
        Factory = ctx => new RegimeNode(ctx.Params.Int("lastMonth", 12), ctx.Params.StrOrNull("history")),
    };

    private RegimeState _state = new();

    public void Evaluate(EvalContext ctx)
    {
        var gate = ctx.IsBarClose && ctx.Dec("price") is { } close
            ? _state.Step(ctx.Bar.EventTime.ToDateTimeUtc(), close, ctx.Bool("pulse"), lastMonth, history)
            : default;
        ctx.Set("baseline", gate.Baseline);
        ctx.Set("ready", gate.Ready);
        ctx.Set("trend", gate.Trend);
    }

    public JsonElement SaveState() => JsonSerializer.SerializeToElement(_state);

    public void LoadState(JsonElement state)
    {
        var restored = state.Deserialize<RegimeState>();
        if (restored?.Closes is null || restored.Closes.Count > 31 || restored.Count is < 0 or > 95 ||
            restored.Closes.Any(c => c <= 0m))
        {
            throw new JsonException("Invalid daily trend history");
        }
        _state = restored;
    }
}
