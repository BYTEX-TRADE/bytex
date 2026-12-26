using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;

namespace Bytex.Community.CarryNodes;

/// <summary>
/// Tracks true mark-to-market account equity (settled balance including funding payments plus open unrealized PnL),
/// enforces a persistent peak-to-trough drawdown circuit breaker across UTC midnight and restarts, and counts down
/// a restart-safe post-loss cooldown in remaining bar closes rather than ephemeral bar indices.
/// </summary>
internal sealed class EquityDrawdownGuardNode : INodeEvaluator, IStatefulNode, IPositionEventObserver
{
    private readonly MarketKey _marketKey;
    private readonly Currency _settlementCurrency;
    private readonly decimal _maxDrawdownPct;
    private readonly int _cooldownBarsAfterLoss;

    private decimal _highWaterMark;
    private bool _halted;
    private int _cooldownRemainingBars;
    private bool _pendingCooldown;
    private long _lastBarEventTimeNanos = long.MinValue;

    public EquityDrawdownGuardNode(NodeBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _marketKey = ctx.MarketKey;
        _settlementCurrency = ctx.Instrument?.SettlementCurrency ?? Currencies.USDT;
        _maxDrawdownPct = Math.Max(0.1m, ctx.Params.Dec("maxDrawdownPct", 10m));
        _cooldownBarsAfterLoss = Math.Max(0, ctx.Params.Int("cooldownBarsAfterLoss", 12));
    }

    public static NodeTypeDescriptor Describe() => new()
    {
        Type = CarryNodesPlugin.Prefix + ".equityDrawdownGuard",
        Kind = NodeKind.Custom,
        DisplayName = "Equity drawdown guard",
        Description = "True MTM high-water-mark drawdown circuit breaker and post-loss bar cooldown persisted across restarts.",
        FaceTemplate = "Halt above {maxDrawdownPct}% DD; cool {cooldownBarsAfterLoss} bars after loss",
        Inputs = [new PortSpec("bars", ValueKind.Bars, Required: true, Label: "bars")],
        Outputs =
        [
            new PortSpec("equity", ValueKind.Series, Label: "MTM equity"),
            new PortSpec("highWaterMark", ValueKind.Series, Label: "high-water mark"),
            new PortSpec("drawdownPct", ValueKind.Series, Label: "drawdown (%)"),
            new PortSpec("cooldownBarsLeft", ValueKind.Series, Label: "cooldown bars"),
            new PortSpec("halted", ValueKind.Bool, Description: "true once max drawdown circuit breaker has tripped"),
            new PortSpec("allowEntry", ValueKind.Bool, Description: "true when neither halted nor cooling down"),
        ],
        Params =
        [
            new ParamSpec { Name = "maxDrawdownPct", Type = ParamType.Decimal, Default = "10", Min = "0.5", Max = "80", Step = "0.5", Label = "Max drawdown (%)" },
            new ParamSpec { Name = "cooldownBarsAfterLoss", Type = ParamType.Int, Default = "12", Min = "0", Max = "500", Label = "Cooldown bars after loss" },
        ],
        Factory = ctx => new EquityDrawdownGuardNode(ctx),
    };

    public void OnPositionEvent(PositionEvent e)
    {
        if (e is PositionClosed closed && closed.MarketKey == _marketKey && closed.RealizedPnl.Amount < 0m)
        {
            _pendingCooldown = true;
        }
    }

    public void Evaluate(EvalContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        Account? account = ctx.Services.Portfolio.Account(_marketKey.Venue);
        decimal balance = account?.BalanceTotal(_settlementCurrency)?.Amount ?? 0m;
        decimal unrealized = ctx.Services.Portfolio.UnrealizedPnl(_marketKey)?.Amount ?? 0m;
        decimal equity = balance + unrealized;

        if (account is not null && equity > _highWaterMark)
        {
            _highWaterMark = equity;
        }

        decimal drawdownPct = _highWaterMark > 0m
            ? Math.Max(0m, (_highWaterMark - equity) / _highWaterMark * 100m)
            : 0m;

        if (ctx.IsBarClose)
        {
            long barTs = ctx.Bar.EventTime.Value;
            if (barTs != _lastBarEventTimeNanos)
            {
                _lastBarEventTimeNanos = barTs;
                if (_pendingCooldown)
                {
                    _cooldownRemainingBars = _cooldownBarsAfterLoss;
                    _pendingCooldown = false;
                }
                else if (_cooldownRemainingBars > 0)
                {
                    _cooldownRemainingBars--;
                }
            }
        }

        if (!_halted && _highWaterMark > 0m && drawdownPct >= _maxDrawdownPct)
        {
            _halted = true;
            ctx.Services.CancelAllOrders(_marketKey);
            ctx.Services.CloseAllPositions(_marketKey);
            ctx.Emit("ddHalt", string.Create(CultureInfo.InvariantCulture, $"equity drawdown {drawdownPct:0.##}% reached {_maxDrawdownPct:0.##}% limit; flattened and halted"));
        }

        ctx.Set("equity", equity);
        ctx.Set("highWaterMark", _highWaterMark);
        ctx.Set("drawdownPct", drawdownPct);
        ctx.Set("cooldownBarsLeft", (decimal)_cooldownRemainingBars);
        ctx.Set("halted", _halted);
        ctx.Set("allowEntry", !_halted && _cooldownRemainingBars == 0);
    }

    public JsonElement SaveState() => JsonSerializer.SerializeToElement(new StoredState(
        _highWaterMark.ToString(CultureInfo.InvariantCulture),
        _halted,
        _cooldownRemainingBars,
        _pendingCooldown,
        _lastBarEventTimeNanos));

    public void LoadState(JsonElement state)
    {
        _highWaterMark = 0m;
        _halted = false;
        _cooldownRemainingBars = 0;
        _pendingCooldown = false;
        _lastBarEventTimeNanos = long.MinValue;

        if (state.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        StoredState? stored = state.Deserialize<StoredState>();
        if (stored is null)
        {
            return;
        }

        if (decimal.TryParse(stored.HighWaterMark, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal hwm))
        {
            _highWaterMark = hwm;
        }

        _halted = stored.Halted;
        _cooldownRemainingBars = Math.Max(0, stored.CooldownRemainingBars);
        _pendingCooldown = stored.PendingCooldown;
        _lastBarEventTimeNanos = stored.LastBarEventTimeNanos;
    }

    private sealed record StoredState(
        string HighWaterMark,
        bool Halted,
        int CooldownRemainingBars,
        bool PendingCooldown,
        long LastBarEventTimeNanos);
}
