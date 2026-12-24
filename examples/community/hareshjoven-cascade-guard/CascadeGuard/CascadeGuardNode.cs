using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Documents.Runtime;

namespace CascadeGuard;

internal sealed class CascadeGuardNode : INodeEvaluator, IBarObserver, IStatefulNode
{
    private const long NanosPerHour = 3_600_000_000_000L;

    private readonly bool _protectLongs;
    private readonly int _lookback;
    private readonly int _fast;
    private readonly decimal _volJump;
    private readonly int _fundingWindow;
    private readonly long _fundingNanos;
    private readonly decimal _fundingPercentile;
    private readonly int _minSignals;
    private readonly int _cooldownBars;

    // Newest last. Refilled by warm-up bars after a restart, so they are not saved.
    private readonly List<(decimal High, decimal Low, decimal Range)> _bars = [];
    private decimal? _lastClose;

    // Funding has no warm-up, so its history is saved.
    private List<decimal> _rates = [];
    private long? _interval;
    private decimal _intervalRate;

    private bool _tripped;
    private int _quietBars;

    public CascadeGuardNode(NodeBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        NodeParams p = ctx.Params;
        _protectLongs = p.Str("protect", "long") != "short";
        _lookback = p.Int("lookback", 288);
        _fast = p.Int("fast", 6);
        _volJump = p.Dec("volJump", 3m);
        _fundingWindow = p.Int("fundingWindow", 90);
        _fundingNanos = p.Int("fundingHours", 8) * NanosPerHour;
        _fundingPercentile = p.Dec("fundingPercentile", 90m);
        _minSignals = p.Int("minSignals", 2);
        _cooldownBars = p.Int("cooldownBars", 144);
        if (_fast >= _lookback)
        {
            throw new InvalidOperationException($"Node {ctx.Node.Id}: 'fast' ({_fast}) must be smaller than 'lookback' ({_lookback}).");
        }
    }

    public void OnBar(Bar bar)
    {
        decimal high = bar.High.Value;
        decimal low = bar.Low.Value;
        decimal reference = _lastClose ?? bar.Open.Value;
        decimal trueRange = Math.Max(high, reference) - Math.Min(low, reference);
        _bars.Add((high, low, reference == 0m ? 0m : trueRange / reference));
        if (_bars.Count > _lookback)
        {
            _bars.RemoveAt(0);
        }

        _lastClose = bar.Close.Value;
    }

    public void Evaluate(EvalContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        bool ready = _bars.Count == _lookback;
        decimal? volRatio = ready ? VolRatio() : null;
        bool rangeBreak = ready && RangeBreak();
        decimal? percentile = FundingRank(ctx.Dec("funding"), ctx.Bar.EventTime.Value);

        int signals = 0;
        signals += volRatio >= _volJump ? 1 : 0;
        signals += rangeBreak ? 1 : 0;
        signals += (_protectLongs ? percentile >= _fundingPercentile : percentile <= 100m - _fundingPercentile) ? 1 : 0;

        bool fired = false;
        if (ready && ctx.IsBarClose)
        {
            fired = Step(signals);
        }

        ctx.Set("safe", ready && !_tripped);
        ctx.Set("tripped", fired);
        ctx.Set("signals", (decimal)signals);
        ctx.Set("rangeBreak", rangeBreak);
        if (volRatio is not null)
        {
            ctx.Set("volRatio", volRatio);
        }

        if (percentile is not null)
        {
            ctx.Set("fundingPercentile", percentile);
        }

        if (fired)
        {
            ctx.Emit("tripped", $"{signals} of 3 cascade warnings", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["volRatio"] = Text(volRatio),
                ["fundingPercentile"] = Text(percentile),
                ["rangeBreak"] = rangeBreak ? "true" : "false",
            });
        }
    }

    public JsonElement SaveState() => JsonSerializer.SerializeToElement(new StoredState(_rates, _interval, _intervalRate, _tripped, _quietBars));

    public void LoadState(JsonElement state)
    {
        if (state.ValueKind != JsonValueKind.Object || state.Deserialize<StoredState>() is not { } stored)
        {
            return;
        }

        _rates = stored.Rates ?? [];
        _interval = stored.Interval;
        _intervalRate = stored.IntervalRate;
        _tripped = stored.Tripped;
        _quietBars = stored.QuietBars;
        TrimRates();
    }

    private bool Step(int signals)
    {
        if (signals >= _minSignals)
        {
            bool fired = !_tripped;
            _tripped = true;
            _quietBars = 0;
            return fired;
        }

        if (_tripped && ++_quietBars >= _cooldownBars)
        {
            _tripped = false;
        }

        return false;
    }

    private decimal? VolRatio()
    {
        decimal recent = 0m;
        decimal baseline = 0m;
        int split = _bars.Count - _fast;
        for (int i = 0; i < _bars.Count; i++)
        {
            if (i < split)
            {
                baseline += _bars[i].Range;
            }
            else
            {
                recent += _bars[i].Range;
            }
        }

        return baseline == 0m ? null : recent / _fast / (baseline / split);
    }

    private bool RangeBreak()
    {
        decimal close = _lastClose ?? 0m;
        for (int i = 0; i < _bars.Count - 1; i++)
        {
            if (_protectLongs ? _bars[i].Low <= close : _bars[i].High >= close)
            {
                return false;
            }
        }

        return true;
    }

    // Ties count half, so a rate that sits at the venue's default most of the time ranks in the middle.
    private decimal? FundingRank(decimal? rate, long now)
    {
        if (rate is not { } current)
        {
            return null;
        }

        long interval = now / _fundingNanos;
        if (_interval is { } previous && previous != interval)
        {
            _rates.Add(_intervalRate);
            TrimRates();
        }

        _interval = interval;
        _intervalRate = current;
        if (_rates.Count < _fundingWindow)
        {
            return null;
        }

        int below = _rates.Count(r => r < current);
        int equal = _rates.Count(r => r == current);
        return 100m * (below + (equal / 2m)) / _rates.Count;
    }

    private void TrimRates()
    {
        if (_rates.Count > _fundingWindow)
        {
            _rates.RemoveRange(0, _rates.Count - _fundingWindow);
        }
    }

    private static string Text(decimal? value) => value?.ToString("0.##", CultureInfo.InvariantCulture) ?? "unknown";

    private sealed record StoredState(List<decimal>? Rates, long? Interval, decimal IntervalRate, bool Tripped, int QuietBars);
}
