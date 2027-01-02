using System.Text.Json;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;

namespace SessionRepair;

// Each input is a completed 1m candle. The original document emits "first" once per UTC day.
public sealed class RecoveryState
{
    public DateTime Last { get; set; }
    public decimal Open { get; set; }
    public decimal Floor { get; set; }
    public decimal Retest { get; set; }
    public List<decimal> History { get; set; } = [];
    public int First { get; set; }
    public int Failure { get; set; }
    public int Streak { get; set; }
    public bool Rising { get; set; }
    public bool Done { get; set; }

    public (bool RisingEntry, bool Second, bool Candidate) Step(
        DateTime end, decimal open, decimal low, decimal close, bool first)
    {
        if (end <= Last)
        {
            return default;
        }
        var day = end.AddTicks(-1).Date;
        if (Last <= day)
        {
            Open = open;
            Floor = low;
            Retest = decimal.MaxValue;
            First = Failure = Streak = 0;
            Rising = false;
            History.Clear();
            Done = end != day.AddMinutes(1);
        }
        else if (end != Last.AddMinutes(1))
        {
            Done = true;
        }
        Last = end;
        int minute = (int)(end - day).TotalMinutes;
        if (Done || minute > 1020)
        {
            return default;
        }
        if (First == 0)
        {
            Floor = Math.Min(Floor, low);
            if (first && minute <= 960)
            {
                // History ends one bar before the pulse. Exclude the other two confirming lows.
                First = minute;
                Rising = History.Count == 32 &&
                    History.Skip(15).Take(15).Min() > History.Take(15).Min();
                return (Rising, false, false);
            }
            if (History.Count == 32)
            {
                History.RemoveAt(0);
            }
            History.Add(low);
            return default;
        }
        if (Failure == 0)
        {
            if (minute - First > 60)
            {
                Done = true;
            }
            else if (close < Open)
            {
                Failure = minute;
                Retest = low;
            }
            return default;
        }
        if (minute - Failure > 60)
        {
            Done = true;
            return default;
        }
        Retest = Math.Min(Retest, low);
        Streak = close > Open ? Streak + 1 : 0;
        if (Streak < 3)
        {
            return default;
        }
        Done = true;
        return (false, true, Rising && Retest > Floor);
    }
}

internal sealed class StructureNode : INodeEvaluator, IStatefulNode
{
    public static NodeTypeDescriptor Descriptor { get; } = new()
    {
        Type = "sessionrepair.structure",
        Kind = NodeKind.Custom,
        DisplayName = "Recovery structure",
        FaceTemplate = "Track a failed UTC recovery and one retest on minute closes",
        Description = "Compare two preceding low windows before the three-bar signal.",
        Inputs = [new PortSpec("first", ValueKind.Bool, Required: true)],
        Outputs = [new PortSpec("rising", ValueKind.Bool), new PortSpec("second", ValueKind.Bool),
                   new PortSpec("candidate", ValueKind.Bool)],
        Factory = _ => new StructureNode(),
    };

    private RecoveryState _state = new();

    public void Evaluate(EvalContext ctx)
    {
        var bar = ctx.Bar;
        var signal = ctx.IsBarClose
            ? _state.Step(bar.EventTime.ToDateTimeUtc(), bar.Open.Value, bar.Low.Value,
                bar.Close.Value, ctx.Bool("first"))
            : default;
        ctx.Set("rising", signal.RisingEntry);
        ctx.Set("second", signal.Second);
        ctx.Set("candidate", signal.Candidate);
    }

    public JsonElement SaveState() => JsonSerializer.SerializeToElement(_state);

    public void LoadState(JsonElement state) =>
        _state = state.Deserialize<RecoveryState>() ?? throw new JsonException("Missing recovery state");
}
