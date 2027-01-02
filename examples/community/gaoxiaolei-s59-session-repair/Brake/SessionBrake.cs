using System.Text.Json;
using System.Text.Json.Serialization;
using Bytex.Core.Model.Events;
using Bytex.Core.Plugins;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;

namespace SessionRepair;

public sealed class SessionBrake : IPlugin, INodeTypeProvider
{
    public string Id => "sessionrepair.brake";
    public string Version => "1.3.0";
    public string TypePrefix => "sessionrepair";
    public void Register(IPluginRegistry registry) { }

    public IEnumerable<NodeTypeDescriptor> NodeTypes()
    {
        yield return StructureNode.Descriptor;
        yield return TrendNode.Descriptor;
        yield return RegimeNode.Descriptor;
        yield return new NodeTypeDescriptor
        {
            Type = "sessionrepair.brake",
            Kind = NodeKind.Custom,
            DisplayName = "Closed-equity brake",
            FaceTemplate = "Reduce capped size or pause after losses",
            Description = "For a single spot strategy starting flat in a dedicated cash account.",
            Inputs = [new PortSpec("capped", ValueKind.Quantity, Required: true)],
            Outputs = [new PortSpec("size", ValueKind.Quantity), new PortSpec("allow", ValueKind.Bool)],
            Factory = ctx => new BrakeNode(ctx),
        };
    }
}

public sealed record Ledger(
    [property: JsonRequired] decimal Equity, [property: JsonRequired] decimal Peak,
    [property: JsonRequired] int Losses, [property: JsonRequired] DateOnly? Resume)
{
    public Ledger Close(decimal net, DateOnly day)
    {
        decimal equity = Equity + net;
        int losses = net < 0m ? Losses + 1 : 0;
        return new Ledger(equity, Math.Max(Peak, equity), losses == 3 ? 0 : losses,
            losses == 3 ? day.AddDays(3) : null);
    }

    public decimal Scale(DateOnly day)
    {
        if (Equity <= Peak * .99m || day < Resume)
        {
            return 0m;
        }
        return Equity <= Peak * .995m ? .5m : 1m;
    }

    public decimal Size(DateOnly day, decimal capped, decimal step, decimal minimum)
    {
        decimal size = decimal.Floor(capped * Scale(day) / step) * step;
        return size >= minimum ? size : 0m;
    }

    public static Ledger Restore(JsonElement snapshot)
    {
        var saved = snapshot.Deserialize<Ledger>();
        if (saved is null || saved.Peak <= 0 || saved.Equity > saved.Peak || saved.Losses is < 0 or > 2)
        {
            throw new JsonException("Invalid closed-equity state");
        }
        return saved;
    }
}

internal sealed class BrakeNode(NodeBuildContext build) : INodeEvaluator, IPositionEventObserver, IStatefulNode
{
    private Ledger? _state;

    // A minute ending at midnight completes the preceding session.
    private static DateOnly Day(DateTime close) => DateOnly.FromDateTime(close.AddTicks(-1));

    public void OnPositionEvent(PositionEvent e)
    {
        if (e is PositionClosed closed && closed.MarketKey == build.MarketKey &&
            closed.StrategyId == build.Services.StrategyId)
        {
            var before = _state ?? throw new InvalidOperationException("Missing starting balance");
            _state = before.Close(closed.RealizedPnl.Amount, Day(closed.EventTime.ToDateTimeUtc()));
        }
    }

    public void Evaluate(EvalContext ctx)
    {
        ctx.Set("allow", false);
        var instrument = build.Instrument ?? ctx.Services.Cache.Instrument(build.MarketKey);
        if (instrument is null)
        {
            return;
        }
        if (_state is null)
        {
            var cash = ctx.Services.Cache.AccountForVenue(instrument.Venue)?.BalanceFree(instrument.QuoteCurrency);
            if (cash is null || cash.Value.Amount <= 0m)
            {
                return;
            }
            _state = new Ledger(cash.Value.Amount, cash.Value.Amount, 0, null);
        }
        if (ctx.Dec("capped") is not { } capped)
        {
            return;
        }
        var size = _state.Size(Day(ctx.Bar.EventTime.ToDateTimeUtc()), capped,
            instrument.SizeIncrement.Value, instrument.MinQuantity?.Value ?? 0m);
        if (size > 0m)
        {
            ctx.Set("size", size);
            ctx.Set("allow", true);
        }
    }

    public JsonElement SaveState() => JsonSerializer.SerializeToElement(_state);
    public void LoadState(JsonElement state) =>
        _state = state.ValueKind == JsonValueKind.Null ? null : Ledger.Restore(state);
}
