using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Plugins;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Indicators;

namespace VolRegimeBrake.Nodes;

/// <summary>
/// Provides the <c>vrb.*</c> custom document nodes used by the Adaptive Volatility-Compression Breakout strategy:
/// <list type="bullet">
///   <item><description><c>vrb.compression</c>: rolling short-vs-long True-Range-% volatility compression ratio.</description></item>
///   <item><description><c>vrb.drawdownBrake</c>: stateful realized-drawdown and consecutive-loss circuit-breaker with restart-safe cooldown latch.</description></item>
/// </list>
/// </summary>
public sealed class VolRegimeBrakePlugin : IPlugin, INodeTypeProvider
{
    public const string Prefix = "vrb";

    public string Id => "community.saiyidinafadhailamal.vol-regime-brake";

    public string Version => typeof(VolRegimeBrakePlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public string TypePrefix => Prefix;

    public void Register(IPluginRegistry registry)
    {
    }

    public IEnumerable<NodeTypeDescriptor> NodeTypes()
    {
        yield return new NodeTypeDescriptor
        {
            Type = Prefix + ".compression",
            Kind = NodeKind.Custom,
            DisplayName = "Volatility compression",
            Description = "Compares short-horizon and long-horizon average True Range (% of close) to detect volatility compression regimes.",
            FaceTemplate = "TR% ratio ({shortPeriod}/{lookback}) <= {maxRatio}",
            Inputs = [new PortSpec("bars", ValueKind.Bars, Required: true, Label: "bars")],
            Outputs =
            [
                new PortSpec("ratio", ValueKind.Series, Label: "Vol ratio", Unit: PortUnit.Ratio, Min: 0m),
                new PortSpec("shortVolPct", ValueKind.Series, Label: "Short TR %", Unit: PortUnit.Percent, Min: 0m),
                new PortSpec("longVolPct", ValueKind.Series, Label: "Long TR %", Unit: PortUnit.Percent, Min: 0m),
                new PortSpec("compressed", ValueKind.Bool, Label: "Compressed", Description: "true once warmed up and short/long TR% ratio is at or below maxRatio"),
                new PortSpec("ready", ValueKind.Bool, Label: "Ready", Description: "true once the long lookback window is full"),
            ],
            Params =
            [
                new ParamSpec
                {
                    Name = "shortPeriod",
                    Type = ParamType.Int,
                    Default = "24",
                    Min = "2",
                    Max = "500",
                    Label = "Short window (bars)",
                    Description = "Number of recent bars averaged for short-term True Range %.",
                },
                new ParamSpec
                {
                    Name = "lookback",
                    Type = ParamType.Int,
                    Default = "168",
                    Min = "4",
                    Max = "5000",
                    Label = "Long window (bars)",
                    Description = "Baseline lookback window averaged for long-term True Range %.",
                },
                new ParamSpec
                {
                    Name = "maxRatio",
                    Type = ParamType.Decimal,
                    Default = "0.90",
                    Min = "0.10",
                    Max = "3.00",
                    Step = "0.05",
                    Label = "Max compression ratio",
                    Description = "Upper threshold on shortVol / longVol below which the market counts as compressed.",
                },
            ],
            Factory = ctx => new VolatilityCompressionNode(ctx),
        };

        yield return new NodeTypeDescriptor
        {
            Type = Prefix + ".drawdownBrake",
            Kind = NodeKind.Risk,
            DisplayName = "Drawdown circuit-breaker",
            Description = "Pauses new entries for a fixed number of closed bars after consecutive losing trades or an episode realized drawdown, and engages a hard stop past the cumulative drawdown ceiling. State survives process restarts.",
            FaceTemplate = "Pause {cooldownBars} bars after {maxConsecutiveLosses} losses or {episodeDrawdownPct}% DD (hard stop {hardStopDrawdownPct}%)",
            Inputs = [],
            Outputs =
            [
                new PortSpec("allowed", ValueKind.Bool, Label: "Entries allowed"),
                new PortSpec("inCooldown", ValueKind.Bool, Label: "In cooldown or halted"),
                new PortSpec("drawdownPct", ValueKind.Series, Label: "Realized drawdown %", Unit: PortUnit.Percent, Min: 0m, Max: 100m),
                new PortSpec("consecutiveLosses", ValueKind.Series, Label: "Consecutive losses", Unit: PortUnit.Unbounded, Min: 0m),
                new PortSpec("barsLeft", ValueKind.Series, Label: "Cooldown bars left", Unit: PortUnit.Unbounded, Min: 0m),
                new PortSpec("trips", ValueKind.Series, Label: "Brake trips", Unit: PortUnit.Unbounded, Min: 0m),
            ],
            Params =
            [
                new ParamSpec
                {
                    Name = "episodeDrawdownPct",
                    Type = ParamType.Decimal,
                    Default = "4.0",
                    Min = "0.1",
                    Max = "50",
                    Step = "0.5",
                    Label = "Episode drawdown (%)",
                    Unit = "%",
                    Description = "Realized drawdown from the current episode equity peak that triggers a cooldown pause.",
                },
                new ParamSpec
                {
                    Name = "hardStopDrawdownPct",
                    Type = ParamType.Decimal,
                    Default = "15.0",
                    Min = "1",
                    Max = "95",
                    Step = "1",
                    Label = "Hard stop drawdown (%)",
                    Unit = "%",
                    Description = "Cumulative peak-to-trough realized drawdown that halts new entries until reset.",
                },
                new ParamSpec
                {
                    Name = "maxConsecutiveLosses",
                    Type = ParamType.Int,
                    Default = "3",
                    Min = "1",
                    Max = "50",
                    Label = "Max consecutive losses",
                    Description = "Consecutive losing closed trades that trigger a cooldown pause.",
                },
                new ParamSpec
                {
                    Name = "cooldownBars",
                    Type = ParamType.Int,
                    Default = "72",
                    Min = "1",
                    Max = "10000",
                    Label = "Cooldown (bars)",
                    Description = "Closed bars to wait after the brake trips before allowing new entries.",
                },
                new ParamSpec
                {
                    Name = "referenceCapital",
                    Type = ParamType.Decimal,
                    Default = "100000",
                    Min = "1",
                    Max = "1000000000",
                    Label = "Fallback reference capital",
                    Description = "Quote capital baseline used if the venue account balance is unavailable on the first bar.",
                },
            ],
            Factory = ctx => new DrawdownBrakeNode(ctx),
        };
    }
}

/// <summary>
/// Measures volatility compression as the ratio of a short rolling average of True Range (% of close)
/// to a longer baseline rolling average, using fixed-point decimal arithmetic only.
/// </summary>
public sealed class VolatilityCompressionNode : INodeEvaluator, IBarObserver
{
    private readonly RollingWindow _shortWindow;
    private readonly RollingWindow _longWindow;
    private readonly decimal _maxRatio;
    private decimal? _prevClose;
    private long _lastBarTs = long.MinValue;

    public VolatilityCompressionNode(NodeBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        int lookback = Math.Max(4, ctx.Params.Int("lookback", 168));
        int shortPeriod = Math.Clamp(ctx.Params.Int("shortPeriod", 24), 2, lookback);
        _shortWindow = new RollingWindow(shortPeriod);
        _longWindow = new RollingWindow(lookback);
        _maxRatio = ctx.Params.Dec("maxRatio", 0.90m);
    }

    public void OnBar(Bar bar) => Observe(bar);

    public void Evaluate(EvalContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (ctx.IsBarClose && ctx.Bars("bars") is { } bar)
        {
            Observe(bar);
        }

        bool ready = _longWindow.IsFull;
        ctx.Set("ready", ready);
        if (!ready)
        {
            ctx.Set("compressed", false);
            return;
        }

        decimal shortAvg = _shortWindow.Average;
        decimal longAvg = _longWindow.Average;
        decimal ratio = longAvg > 0m ? shortAvg / longAvg : 1m;

        ctx.Set("shortVolPct", shortAvg);
        ctx.Set("longVolPct", longAvg);
        ctx.Set("ratio", ratio);
        ctx.Set("compressed", ratio <= _maxRatio);
    }

    private void Observe(Bar bar)
    {
        long ts = bar.EventTime.Value;
        if (ts <= _lastBarTs)
        {
            return;
        }

        decimal high = bar.High.Value;
        decimal low = bar.Low.Value;
        decimal close = bar.Close.Value;

        decimal range = Math.Max(0m, high - low);
        decimal tr = _prevClose is { } prev
            ? Math.Max(range, Math.Max(Math.Abs(high - prev), Math.Abs(low - prev)))
            : range;

        decimal trPct = close > 0m ? (tr / close) * 100m : 0m;
        _shortWindow.Add(trPct);
        _longWindow.Add(trPct);
        _prevClose = close;
        _lastBarTs = ts;
    }
}

/// <summary>
/// Stateful portfolio circuit-breaker that observes closed positions and latches a restart-safe cooldown
/// countdown keyed by bar timestamps rather than process-local bar indices.
/// </summary>
public sealed class DrawdownBrakeNode : INodeEvaluator, IPositionEventObserver, IStatefulNode
{
    private readonly NodeBuildContext _buildCtx;
    private readonly decimal _episodeDrawdownPct;
    private readonly decimal _hardStopDrawdownPct;
    private readonly int _maxConsecutiveLosses;
    private readonly int _cooldownBars;
    private readonly decimal _referenceCapital;

    private decimal _initialCapital;
    private bool _capitalFromAccount;
    private decimal _cumRealizedPnl;
    private decimal _peakRealizedPnl;
    private decimal _episodePeakPnl;
    private int _consecutiveLosses;
    private int _remainingCooldownBars;
    private int _trips;
    private bool _hardStopped;
    private bool _pendingTrip;
    private string? _pendingReason;
    private long _lastEvaluatedBarTs = long.MinValue;

    public DrawdownBrakeNode(NodeBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _buildCtx = ctx;
        _episodeDrawdownPct = ctx.Params.Dec("episodeDrawdownPct", 4.0m);
        _hardStopDrawdownPct = ctx.Params.Dec("hardStopDrawdownPct", 15.0m);
        _maxConsecutiveLosses = Math.Max(1, ctx.Params.Int("maxConsecutiveLosses", 3));
        _cooldownBars = Math.Max(1, ctx.Params.Int("cooldownBars", 72));
        _referenceCapital = Math.Max(1m, ctx.Params.Dec("referenceCapital", 100_000m));
    }

    public void OnPositionEvent(PositionEvent e)
    {
        if (e is not PositionClosed closed
            || closed.MarketKey != _buildCtx.MarketKey
            || closed.StrategyId != _buildCtx.Services.StrategyId)
        {
            return;
        }

        TryCaptureAccountCapital(lockFallback: true);
        decimal pnl = closed.RealizedPnl.Amount;
        _cumRealizedPnl += pnl;
        if (_cumRealizedPnl > _peakRealizedPnl)
        {
            _peakRealizedPnl = _cumRealizedPnl;
        }

        if (_cumRealizedPnl > _episodePeakPnl)
        {
            _episodePeakPnl = _cumRealizedPnl;
        }

        _consecutiveLosses = pnl < 0m ? _consecutiveLosses + 1 : 0;

        decimal totalDdPct = CurrentDrawdownPct();
        decimal episodePeakEquity = _initialCapital + _episodePeakPnl;
        decimal episodeDdPct = episodePeakEquity > 0m
            ? Math.Max(0m, (_episodePeakPnl - _cumRealizedPnl) / episodePeakEquity * 100m)
            : 0m;

        if (!_hardStopped && totalDdPct >= _hardStopDrawdownPct)
        {
            _hardStopped = true;
            _remainingCooldownBars = 0;
            _pendingTrip = false;
            _pendingReason = string.Format(
                CultureInfo.InvariantCulture,
                "cumulative realized drawdown {0:0.##}% reached hard stop {1:0.##}%",
                totalDdPct,
                _hardStopDrawdownPct);
            return;
        }

        if (!_hardStopped && (_consecutiveLosses >= _maxConsecutiveLosses || episodeDdPct >= _episodeDrawdownPct))
        {
            _pendingTrip = true;
            _pendingReason = _consecutiveLosses >= _maxConsecutiveLosses
                ? string.Format(CultureInfo.InvariantCulture, "{0} consecutive losing trades", _consecutiveLosses)
                : string.Format(CultureInfo.InvariantCulture, "episode realized drawdown {0:0.##}% >= {1:0.##}%", episodeDdPct, _episodeDrawdownPct);
            _consecutiveLosses = 0;
            _episodePeakPnl = _cumRealizedPnl;
        }
    }

    public void Evaluate(EvalContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        TryCaptureAccountCapital(lockFallback: false);

        long barTs = ctx.Bar.EventTime.Value;
        bool isNewClosedBar = ctx.IsBarClose && barTs > _lastEvaluatedBarTs;
        if (isNewClosedBar)
        {
            if (_remainingCooldownBars > 0)
            {
                _remainingCooldownBars--;
                if (_remainingCooldownBars == 0 && !_hardStopped && !_pendingTrip)
                {
                    ctx.Emit("brake", "drawdown brake cooldown expired; entries re-enabled");
                }
            }

            _lastEvaluatedBarTs = barTs;
        }

        if (_pendingTrip)
        {
            _remainingCooldownBars = _cooldownBars;
            _trips++;
            _pendingTrip = false;
            string reason = _pendingReason ?? "risk threshold exceeded";
            _pendingReason = null;
            ctx.Emit(
                "brake",
                string.Format(CultureInfo.InvariantCulture, "drawdown brake tripped ({0}): pausing entries for {1} bars", reason, _cooldownBars),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["trips"] = _trips.ToString(CultureInfo.InvariantCulture),
                    ["barsLeft"] = _remainingCooldownBars.ToString(CultureInfo.InvariantCulture),
                    ["drawdownPct"] = CurrentDrawdownPct().ToString("0.####", CultureInfo.InvariantCulture),
                });
        }
        else if (_hardStopped && _pendingReason is not null)
        {
            string reason = _pendingReason;
            _pendingReason = null;
            ctx.Emit(
                "brake",
                string.Format(CultureInfo.InvariantCulture, "hard drawdown stop engaged ({0})", reason),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["drawdownPct"] = CurrentDrawdownPct().ToString("0.####", CultureInfo.InvariantCulture),
                });
        }

        bool allowed = !_hardStopped && _remainingCooldownBars == 0;
        ctx.Set("allowed", allowed);
        ctx.Set("inCooldown", !allowed);
        ctx.Set("drawdownPct", CurrentDrawdownPct());
        ctx.Set("consecutiveLosses", (decimal)_consecutiveLosses);
        ctx.Set("barsLeft", (decimal)_remainingCooldownBars);
        ctx.Set("trips", (decimal)_trips);
    }

    public JsonElement SaveState() => JsonSerializer.SerializeToElement(new StoredState(
        _initialCapital,
        _capitalFromAccount,
        _cumRealizedPnl,
        _peakRealizedPnl,
        _episodePeakPnl,
        _consecutiveLosses,
        _remainingCooldownBars,
        _trips,
        _hardStopped,
        _pendingTrip,
        _pendingReason,
        _lastEvaluatedBarTs));

    public void LoadState(JsonElement state)
    {
        if (state.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        StoredState? stored = state.Deserialize<StoredState>();
        if (stored is null)
        {
            return;
        }

        _initialCapital = Math.Max(0m, stored.InitialCapital);
        _capitalFromAccount = stored.CapitalFromAccount;
        _cumRealizedPnl = stored.CumRealizedPnl;
        _peakRealizedPnl = stored.PeakRealizedPnl;
        _episodePeakPnl = stored.EpisodePeakPnl;
        _consecutiveLosses = Math.Max(0, stored.ConsecutiveLosses);
        _remainingCooldownBars = Math.Max(0, stored.RemainingCooldownBars);
        _trips = Math.Max(0, stored.Trips);
        _hardStopped = stored.HardStopped;
        _pendingTrip = stored.PendingTrip;
        _pendingReason = stored.PendingReason;
        _lastEvaluatedBarTs = stored.LastEvaluatedBarTs;
    }

    private void TryCaptureAccountCapital(bool lockFallback)
    {
        if (_capitalFromAccount || (_initialCapital > 0m && lockFallback))
        {
            return;
        }

        Instrument? instrument = _buildCtx.Instrument ?? _buildCtx.Services.Cache.Instrument(_buildCtx.MarketKey);
        if (instrument is not null)
        {
            Account? account = _buildCtx.Services.Cache.AccountForVenue(instrument.Venue);
            if (account is not null)
            {
                decimal? total = account.BalanceTotal(account is MarginAccount ? instrument.SettlementCurrency : instrument.QuoteCurrency)?.Amount;
                if (total is > 0m)
                {
                    // Adjust out any realized P&L already accrued before the account snapshot arrived.
                    _initialCapital = Math.Max(1m, total.Value - _cumRealizedPnl);
                    _capitalFromAccount = true;
                    return;
                }
            }
        }

        if (lockFallback && _initialCapital <= 0m)
        {
            _initialCapital = _referenceCapital;
        }
    }

    private decimal CurrentDrawdownPct()
    {
        decimal baseline = _initialCapital > 0m ? _initialCapital : _referenceCapital;
        decimal peakEquity = baseline + _peakRealizedPnl;
        if (peakEquity <= 0m)
        {
            return 0m;
        }

        return Math.Max(0m, (_peakRealizedPnl - _cumRealizedPnl) / peakEquity * 100m);
    }

    private sealed record StoredState(
        decimal InitialCapital,
        bool CapitalFromAccount,
        decimal CumRealizedPnl,
        decimal PeakRealizedPnl,
        decimal EpisodePeakPnl,
        int ConsecutiveLosses,
        int RemainingCooldownBars,
        int Trips,
        bool HardStopped,
        bool PendingTrip,
        string? PendingReason,
        long LastEvaluatedBarTs);
}
