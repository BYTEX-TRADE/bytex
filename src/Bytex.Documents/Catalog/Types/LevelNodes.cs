using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Serialization;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Catalog.Types;

internal static class LevelNodes
{
    private static readonly PortSpec BarsIn = new("bars", ValueKind.Bars, Required: true, Label: "bars");

    public static IEnumerable<NodeTypeDescriptor> All()
    {
        yield return new NodeTypeDescriptor
        {
            Type = "level.range",
            Kind = NodeKind.Level,
            DisplayName = "Range",
            Description = "Highest high and lowest low of the last N completed bars.",
            FaceTemplate = "Range high and low of the last {lookback} bars",
            Inputs = [BarsIn],
            Outputs = [new PortSpec("high", ValueKind.Price), new PortSpec("low", ValueKind.Price), new PortSpec("mid", ValueKind.Price), new PortSpec("width", ValueKind.Series), new PortSpec("ready", ValueKind.Bool)],
            Params = [P.Int("lookback", 20, 2, 5000), P.Bool("excludeCurrent", true, "Exclude the current bar", "Use only completed bars, so the current bar can break the range.")],
            Factory = ctx => new RangeNode(ctx),
        };

        yield return new NodeTypeDescriptor
        {
            Type = "level.swing",
            Kind = NodeKind.Level,
            DisplayName = "Swing points",
            Description = "The last confirmed pivot high and pivot low (a bar higher or lower than its neighbours on both sides).",
            FaceTemplate = "Swing high and low, strength {strength}",
            Inputs = [BarsIn],
            Outputs = [new PortSpec("high", ValueKind.Price), new PortSpec("low", ValueKind.Price), new PortSpec("newHigh", ValueKind.Pulse), new PortSpec("newLow", ValueKind.Pulse)],
            Params = [P.Int("strength", 3, 1, 50, "Strength", null, "Bars on each side that must be lower (for a high) or higher (for a low).")],
            Factory = ctx => new SwingNode(ctx),
        };

        yield return new NodeTypeDescriptor
        {
            Type = "level.session",
            Kind = NodeKind.Level,
            DisplayName = "Session levels",
            Description = "Open, high, and low since the session boundary (a UTC time of day).",
            FaceTemplate = "Session open, high and low since {boundary} UTC",
            Inputs = [BarsIn],
            Outputs = [new PortSpec("open", ValueKind.Price), new PortSpec("high", ValueKind.Price), new PortSpec("low", ValueKind.Price), new PortSpec("barsInSession", ValueKind.Series), new PortSpec("sessionStart", ValueKind.Pulse)],
            Params = [P.Time("boundary", "00:00", "Session boundary")],
            Factory = ctx => new SessionNode(ctx),
        };

        yield return new NodeTypeDescriptor
        {
            Type = "level.vwapBands",
            Kind = NodeKind.Level,
            DisplayName = "VWAP bands",
            Description = "Daily VWAP with bands at k standard deviations of price around it.",
            FaceTemplate = "VWAP ± {k} σ",
            Inputs = [BarsIn],
            Outputs = [new PortSpec("vwap", ValueKind.Price), new PortSpec("upper", ValueKind.Price), new PortSpec("lower", ValueKind.Price), new PortSpec("ready", ValueKind.Bool)],
            Params = [P.Dec("k", 1m, 0.1m, 5m, 0.1m), P.Int("period", 50, 2, 5000, "Deviation window")],
            Factory = ctx => new VwapBandsNode(ctx),
        };

        yield return new NodeTypeDescriptor
        {
            Type = "level.fib",
            Kind = NodeKind.Level,
            DisplayName = "Fibonacci",
            Description = "Retracement levels between a high and a low.",
            FaceTemplate = "Fibonacci retracements of {high} to {low}",
            Inputs = [new PortSpec("high", ValueKind.Price, Required: true), new PortSpec("low", ValueKind.Price, Required: true)],
            Outputs = [new PortSpec("r236", ValueKind.Price), new PortSpec("r382", ValueKind.Price), new PortSpec("r500", ValueKind.Price), new PortSpec("r618", ValueKind.Price), new PortSpec("r786", ValueKind.Price)],
            Params =
            [
                P.Enum("direction", "up", "Direction", "Which way the move being retraced went.",
                    P.Choice("up", "Retracing a rise", "The move went up, so the levels are measured down from the high."),
                    P.Choice("down", "Retracing a fall", "The move went down, so the levels are measured up from the low.")),
            ],
            Factory = ctx => new FibNode(ctx),
        };

        yield return new NodeTypeDescriptor
        {
            Type = "level.pinned",
            Kind = NodeKind.Level,
            DisplayName = "Pinned price",
            Description = "A price the user set by hand, on the chart or in the inspector.",
            FaceTemplate = "Price {price}",
            Outputs = [new PortSpec("price", ValueKind.Price)],
            Params = [P.Dec("price", 0m, 0m, null, null, "Price", null, "Set by dragging on the chart.")],
            Factory = ctx => new PinnedNode(ctx),
        };

        yield return new NodeTypeDescriptor
        {
            Type = "level.prevBar",
            Kind = NodeKind.Level,
            DisplayName = "Previous bar",
            Description = "Open, high, low, and close of the bar before the current one.",
            FaceTemplate = "Previous bar",
            Inputs = [BarsIn],
            Outputs = [new PortSpec("open", ValueKind.Price), new PortSpec("high", ValueKind.Price), new PortSpec("low", ValueKind.Price), new PortSpec("close", ValueKind.Price), new PortSpec("ready", ValueKind.Bool)],
            Params = [P.Int("back", 1, 1, 500, "Bars back")],
            Factory = ctx => new PrevBarNode(ctx),
        };

        yield return new NodeTypeDescriptor
        {
            Type = "level.channel",
            Kind = NodeKind.Level,
            DisplayName = "Regression channel",
            Description = "Linear regression of closes over the lookback with bands at k standard deviations.",
            FaceTemplate = "Regression channel over {lookback} bars ± {k} σ",
            Inputs = [BarsIn],
            Outputs = [new PortSpec("mid", ValueKind.Price), new PortSpec("upper", ValueKind.Price), new PortSpec("lower", ValueKind.Price), new PortSpec("slope", ValueKind.Series), new PortSpec("ready", ValueKind.Bool)],
            Params = [P.Int("lookback", 50, 3, 5000), P.Dec("k", 2m, 0.1m, 10m, 0.1m)],
            Factory = ctx => new ChannelNode(ctx),
        };

        yield return new NodeTypeDescriptor
        {
            Type = "level.round",
            Kind = NodeKind.Level,
            DisplayName = "Round numbers",
            Description = "The nearest round price above and below the input, at the given step.",
            FaceTemplate = "Round numbers every {step} around {price}",
            Inputs = [new PortSpec("price", ValueKind.Price, Required: true)],
            Outputs = [new PortSpec("above", ValueKind.Price), new PortSpec("below", ValueKind.Price)],
            Params = [P.Dec("step", 1000m, 0.00000001m, null, null, "Step")],
            Factory = ctx => new RoundNode(ctx),
        };
    }

    private sealed class RangeNode : NodeBase, IBarObserver
    {
        private readonly History _highs;
        private readonly History _lows;
        private readonly bool _excludeCurrent;
        private readonly int _lookback;
        private Bar? _current;

        public RangeNode(NodeBuildContext ctx)
            : base(ctx)
        {
            _lookback = P.Int("lookback", 20);
            _excludeCurrent = P.Bool("excludeCurrent", true);
            _highs = new History(_lookback + 1);
            _lows = new History(_lookback + 1);
        }

        public void OnBar(Bar bar)
        {
            _current = bar;
            _highs.Add(bar.High.Value);
            _lows.Add(bar.Low.Value);
        }

        public override void Evaluate(EvalContext ctx)
        {
            int needed = _excludeCurrent ? _lookback + 1 : _lookback;
            bool ready = _highs.Count >= needed;
            ctx.Set("ready", ready);
            if (!ready)
            {
                return;
            }

            decimal high = decimal.MinValue, low = decimal.MaxValue;
            int last = _excludeCurrent ? _highs.Count - 2 : _highs.Count - 1;
            for (int i = last; i > last - _lookback; i--)
            {
                high = Math.Max(high, _highs[i]);
                low = Math.Min(low, _lows[i]);
            }

            ctx.Set("high", high);
            ctx.Set("low", low);
            ctx.Set("mid", (high + low) / 2m);
            ctx.Set("width", high - low);
        }
    }

    private sealed class SwingNode : NodeBase, IBarObserver, IStatefulNode
    {
        private readonly int _strength;
        private readonly List<Bar> _bars = new();
        private decimal? _high;
        private decimal? _low;
        private bool _newHigh;
        private bool _newLow;

        public JsonElement SaveState() =>
            JsonSerializer.SerializeToElement(new { bars = _bars, high = _high, low = _low }, BytexJson.Options);

        public void LoadState(JsonElement state)
        {
            _bars.Clear();
            _bars.AddRange(state.GetProperty("bars").Deserialize<Bar[]>(BytexJson.Options) ?? []);
            _high = state.TryGetProperty("high", out var h) ? h.Deserialize<decimal?>() : null;
            _low = state.TryGetProperty("low", out var l) ? l.Deserialize<decimal?>() : null;
            _newHigh = _newLow = false;
        }

        public SwingNode(NodeBuildContext ctx)
            : base(ctx)
        {
            _strength = P.Int("strength", 3);
        }

        public void OnBar(Bar bar)
        {
            _newHigh = _newLow = false;
            if (_bars.Count != 0 && _bars[^1].EventTime >= bar.EventTime)
            {
                return;
            }

            _bars.Add(bar);
            int window = _strength * 2 + 1;
            if (_bars.Count > window + 2)
            {
                _bars.RemoveAt(0);
            }

            if (_bars.Count < window)
            {
                return;
            }

            int pivot = _bars.Count - 1 - _strength;
            Bar candidate = _bars[pivot];
            bool isHigh = true, isLow = true;
            for (int i = pivot - _strength; i <= pivot + _strength; i++)
            {
                if (i == pivot)
                {
                    continue;
                }

                if (_bars[i].High.Value >= candidate.High.Value)
                {
                    isHigh = false;
                }

                if (_bars[i].Low.Value <= candidate.Low.Value)
                {
                    isLow = false;
                }
            }

            if (isHigh)
            {
                _high = candidate.High.Value;
                _newHigh = true;
            }

            if (isLow)
            {
                _low = candidate.Low.Value;
                _newLow = true;
            }
        }

        public override void Evaluate(EvalContext ctx)
        {
            if (_high is { } h)
            {
                ctx.Set("high", h);
            }

            if (_low is { } l)
            {
                ctx.Set("low", l);
            }

            ctx.Set("newHigh", _newHigh);
            ctx.Set("newLow", _newLow);
            _newHigh = false;
            _newLow = false;
        }
    }

    private sealed class SessionNode : NodeBase, IBarObserver, IStatefulNode
    {
        private readonly TimeOnly _boundary;
        private DateOnly? _sessionDay;
        private decimal _open, _high, _low;
        private int _bars;
        private bool _started;
        private long? _last;

        public JsonElement SaveState() =>
            JsonSerializer.SerializeToElement(new { day = _sessionDay, open = _open, high = _high, low = _low, bars = _bars, last = _last });

        public void LoadState(JsonElement state)
        {
            _sessionDay = state.GetProperty("day").Deserialize<DateOnly?>();
            _open = state.GetProperty("open").GetDecimal();
            _high = state.GetProperty("high").GetDecimal();
            _low = state.GetProperty("low").GetDecimal();
            _bars = state.GetProperty("bars").GetInt32();
            _last = state.GetProperty("last").Deserialize<long?>();
            _started = false;
        }

        public SessionNode(NodeBuildContext ctx)
            : base(ctx)
        {
            _boundary = P.Time("boundary", new TimeOnly(0, 0));
        }

        public void OnBar(Bar bar)
        {
            _started = false;
            if (_last >= bar.EventTime.Value)
            {
                return;
            }

            _last = bar.EventTime.Value;
            DateTimeOffset t = BarMath.SessionTime(bar);
            DateTimeOffset shifted = t - _boundary.ToTimeSpan();
            DateOnly day = DateOnly.FromDateTime(shifted.UtcDateTime);
            if (_sessionDay != day)
            {
                _sessionDay = day;
                _open = bar.Open.Value;
                _high = bar.High.Value;
                _low = bar.Low.Value;
                _bars = 0;
                _started = true;
            }
            else
            {
                _high = Math.Max(_high, bar.High.Value);
                _low = Math.Min(_low, bar.Low.Value);
            }

            _bars++;
        }

        public override void Evaluate(EvalContext ctx)
        {
            if (_sessionDay is null)
            {
                return;
            }

            ctx.Set("open", _open);
            ctx.Set("high", _high);
            ctx.Set("low", _low);
            ctx.Set("barsInSession", (decimal)_bars);
            ctx.Set("sessionStart", _started);
            _started = false;
        }
    }

    private sealed class VwapBandsNode : NodeBase, IBarObserver, IStatefulNode
    {
        private readonly decimal _k;
        private readonly History _deviations;
        private DateOnly? _day;
        private decimal _pv;
        private decimal _volume;
        private long? _last;

        public JsonElement SaveState() => JsonSerializer.SerializeToElement(new
        {
            day = _day, pv = _pv, volume = _volume, last = _last,
            deviations = Enumerable.Range(0, _deviations.Count).Select(i => _deviations[i]).ToArray(),
        });

        public void LoadState(JsonElement state)
        {
            _day = state.GetProperty("day").Deserialize<DateOnly?>();
            _pv = state.GetProperty("pv").GetDecimal();
            _volume = state.GetProperty("volume").GetDecimal();
            _last = state.GetProperty("last").Deserialize<long?>();
            _deviations.Clear();
            foreach (var sample in state.GetProperty("deviations").EnumerateArray()) { _deviations.Add(sample.GetDecimal()); }
        }

        public VwapBandsNode(NodeBuildContext ctx)
            : base(ctx)
        {
            _k = P.Dec("k", 1m);
            _deviations = new History(P.Int("period", 50));
        }

        public void OnBar(Bar bar)
        {
            if (bar.EventTime.Value <= _last) { return; }
            _last = bar.EventTime.Value;
            DateOnly day = DateOnly.FromDateTime(BarMath.SessionTime(bar).UtcDateTime);
            if (_day != day)
            {
                _day = day;
                _pv = 0m;
                _volume = 0m;
                _deviations.Clear();
            }

            decimal typical = BarMath.Typical(bar);
            _pv += typical * bar.Volume.Value;
            _volume += bar.Volume.Value;
            if (_volume > 0m)
            {
                _deviations.Add(typical - _pv / _volume);
            }
        }

        public override void Evaluate(EvalContext ctx)
        {
            bool ready = _volume > 0m && _deviations.Count >= 2;
            ctx.Set("ready", ready);
            if (!ready)
            {
                return;
            }

            decimal vwap = _pv / _volume;
            // The samples are deviations from VWAP. Re-centering them around their own
            // average would collapse both bands in a persistent one-sided move.
            decimal scale = Math.Max(Math.Abs(_deviations.Min()), Math.Abs(_deviations.Max()));
            decimal squares = 0m;
            for (int i = 0; scale != 0m && i < _deviations.Count; i++)
            {
                decimal normalized = _deviations[i] / scale;
                squares += normalized * normalized;
            }

            decimal sd = scale * Bytex.Indicators.DecimalMath.Sqrt(squares / _deviations.Count);
            ctx.Set("vwap", vwap);
            ctx.Set("upper", vwap + _k * sd);
            ctx.Set("lower", vwap - _k * sd);
        }
    }

    private sealed class FibNode : NodeBase
    {
        public FibNode(NodeBuildContext ctx)
            : base(ctx)
        {
        }

        public override void Evaluate(EvalContext ctx)
        {
            if (ctx.Dec("high") is not { } high || ctx.Dec("low") is not { } low)
            {
                return;
            }

            bool up = P.Str("direction", "up") == "up";
            decimal range = high - low;
            foreach ((string port, decimal ratio) in new[] { ("r236", 0.236m), ("r382", 0.382m), ("r500", 0.5m), ("r618", 0.618m), ("r786", 0.786m) })
            {
                ctx.Set(port, up ? high - range * ratio : low + range * ratio);
            }
        }
    }

    private sealed class PinnedNode : NodeBase
    {
        public PinnedNode(NodeBuildContext ctx)
            : base(ctx)
        {
        }

        public override void Evaluate(EvalContext ctx)
        {
            decimal price = P.Dec("price", 0m);
            if (price > 0m)
            {
                ctx.Set("price", price);
            }
        }
    }

    private sealed class PrevBarNode : NodeBase, IBarObserver, IStatefulNode
    {
        private readonly int _back;
        private readonly List<Bar> _bars = new();

        public JsonElement SaveState() => JsonSerializer.SerializeToElement(_bars, BytexJson.Options);

        public void LoadState(JsonElement state)
        {
            if (state.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("Expected an array of previous bars.");
            }
            Bar[] bars;
            try
            {
                bars = state.Deserialize<Bar[]>(BytexJson.Options)!;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException or OverflowException)
            {
                throw new InvalidDataException("Invalid previous bar checkpoint.", ex);
            }
            _bars.Clear();
            _bars.AddRange(bars);
        }

        public PrevBarNode(NodeBuildContext ctx)
            : base(ctx)
        {
            _back = P.Int("back", 1);
        }

        public void OnBar(Bar bar)
        {
            if (_bars.Count != 0 && _bars[^1].EventTime >= bar.EventTime)
            {
                return;
            }

            _bars.Add(bar);
            if (_bars.Count > _back + 1)
            {
                _bars.RemoveAt(0);
            }
        }

        public override void Evaluate(EvalContext ctx)
        {
            bool ready = _bars.Count > _back;
            ctx.Set("ready", ready);
            if (!ready)
            {
                return;
            }

            Bar b = _bars[_bars.Count - 1 - _back];
            ctx.Set("open", b.Open.Value);
            ctx.Set("high", b.High.Value);
            ctx.Set("low", b.Low.Value);
            ctx.Set("close", b.Close.Value);
        }
    }

    private sealed class ChannelNode : NodeBase, IBarObserver
    {
        private readonly int _lookback;
        private readonly decimal _k;
        private readonly History _closes;

        public ChannelNode(NodeBuildContext ctx)
            : base(ctx)
        {
            _lookback = P.Int("lookback", 50);
            _k = P.Dec("k", 2m);
            _closes = new History(_lookback);
        }

        public void OnBar(Bar bar) => _closes.Add(bar.Close.Value);

        public override void Evaluate(EvalContext ctx)
        {
            bool ready = _closes.IsFull;
            ctx.Set("ready", ready);
            if (!ready)
            {
                return;
            }

            int n = _closes.Count;
            // Center x on its mean and y on the window's minimum, as LinearRegression does, so the
            // slope is a small least-squares quotient instead of a difference of huge raw sums.
            decimal origin = _closes.Min();
            decimal meanX = (n - 1) / 2m;
            decimal sumY = 0m, xx = 0m, xy = 0m;
            for (int i = 0; i < n; i++)
            {
                decimal x = i - meanX;
                decimal y = _closes[i] - origin;
                sumY += y;
                xx += x * x;
                xy += x * y;
            }

            decimal slope = xx == 0m ? 0m : xy / xx;
            decimal meanY = sumY / n;
            decimal mid = origin + meanY + slope * meanX;

            decimal Residual(int i) => _closes[i] - origin - meanY - slope * (i - meanX);

            // Squaring raw residuals underflows for tiny prices and overflows for large ones.
            // Measure them in units of the largest absolute residual first, as VwapBandsNode does
            // with its deviations: the largest becomes exactly 1, so the sum cannot collapse to
            // zero while any residual is nonzero, and every square stays within [0, 1].
            decimal scale = 0m;
            for (int i = 0; i < n; i++)
            {
                scale = Math.Max(scale, Math.Abs(Residual(i)));
            }

            decimal sumSq = 0m;
            for (int i = 0; scale > 0m && i < n; i++)
            {
                decimal error = Residual(i) / scale;
                sumSq += error * error;
            }

            decimal sd = scale * DecimalMathSqrt(sumSq / n);
            ctx.Set("mid", mid);
            ctx.Set("upper", mid + _k * sd);
            ctx.Set("lower", mid - _k * sd);
            ctx.Set("slope", slope);
        }

        private static decimal DecimalMathSqrt(decimal value) => Bytex.Indicators.DecimalMath.Sqrt(value);
    }

    private sealed class RoundNode : NodeBase
    {
        public RoundNode(NodeBuildContext ctx)
            : base(ctx)
        {
        }

        public override void Evaluate(EvalContext ctx)
        {
            if (ctx.Dec("price") is not { } price)
            {
                return;
            }

            decimal step = P.Dec("step", 1000m);
            if (step <= 0m)
            {
                return;
            }

            decimal remainder = price % step;
            decimal below = price - remainder - (remainder < 0m ? step : 0m);
            decimal above = below + step;
            ctx.Set("above", above);
            ctx.Set("below", below);
        }
    }
}
