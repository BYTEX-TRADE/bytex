using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;

namespace Bytex.Community.CarryNodes;

/// <summary>
/// Deduplicates perpetual funding settlements by <see cref="FundingRateUpdate.EventTime"/> and computes an exact
/// fixed-point rolling z-score and carry-to-fee ratio from canonical raw funding rates in <c>ICache.FundingRate</c>.
///
/// <para>
/// Keeping the <c>fundingRate</c> input wired to built-in <c>data.funding:rate</c> ensures <c>EvaluationPlan.NeedsFunding</c>
/// subscribes the funding stream, while reading <see cref="FundingRateUpdate.Rate"/> directly avoids percentage scaling
/// ambiguity and guarantees each 8h settlement enters the rolling window exactly once across hourly bar evaluations.
/// </para>
/// </summary>
internal sealed class FundingZScoreNode : INodeEvaluator, IStatefulNode
{
    private readonly MarketKey _marketKey;
    private readonly int _window;
    private readonly decimal _shortThresholdZ;
    private readonly decimal _longThresholdZ;
    private readonly decimal _minShortFunding;
    private readonly decimal _minLongFunding;
    private readonly decimal _minStdDev;
    private readonly decimal _roundTripFee;
    private readonly int _expectedHoldSettlements;
    private readonly decimal _minShortCarryToFee;
    private readonly decimal _minLongCarryToFee;

    private readonly Queue<decimal> _samples = new();
    private long _lastFundingEventTimeNanos = long.MinValue;
    private decimal _lastRate;
    private decimal _lastZScore;
    private decimal _lastCarryToFee;

    public FundingZScoreNode(NodeBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _marketKey = ctx.MarketKey;
        _window = Math.Max(2, ctx.Params.Int("window", 90));
        _shortThresholdZ = ctx.Params.Dec("shortThresholdZ", 1.5m);
        _longThresholdZ = ctx.Params.Dec("longThresholdZ", 1.5m);
        _minShortFunding = ctx.Params.Dec("minShortFunding", 0.00008m);
        _minLongFunding = ctx.Params.Dec("minLongFunding", -0.00002m);
        _minStdDev = Math.Max(0.000001m, ctx.Params.Dec("minStdDev", 0.00003m));
        _roundTripFee = Math.Max(0.00001m, ctx.Params.Dec("roundTripFee", 0.001m));
        _expectedHoldSettlements = Math.Max(1, ctx.Params.Int("expectedHoldSettlements", 3));
        _minShortCarryToFee = ctx.Params.Dec("minShortCarryToFee", 0.20m);
        _minLongCarryToFee = ctx.Params.Dec("minLongCarryToFee", 0.05m);
    }

    public static NodeTypeDescriptor Describe() => new()
    {
        Type = CarryNodesPlugin.Prefix + ".fundingZScore",
        Kind = NodeKind.Custom,
        DisplayName = "Funding z-score",
        Description = "Rolling z-score of unique perpetual funding settlements with flat-funding floor and carry-sign hurdles.",
        FaceTemplate = "Funding z-score ({window} settlements)",
        Inputs =
        [
            new PortSpec("bars", ValueKind.Bars, Required: true, Label: "bars"),
            new PortSpec("fundingRate", ValueKind.Series, Required: true, Label: "funding rate"),
        ],
        Outputs =
        [
            new PortSpec("zScore", ValueKind.Series, Label: "z-score"),
            new PortSpec("rateBps", ValueKind.Series, Label: "rate (bps)"),
            new PortSpec("carryToFeeRatio", ValueKind.Series, Label: "carry / fee"),
            new PortSpec("crowdedLong", ValueKind.Bool, Description: "true when longs are crowded and pay shorts"),
            new PortSpec("crowdedShort", ValueKind.Bool, Description: "true when shorts are crowded and pay longs"),
            new PortSpec("ready", ValueKind.Bool, Description: "true once the rolling settlement window is full"),
        ],
        Params =
        [
            new ParamSpec { Name = "window", Type = ParamType.Int, Default = "90", Min = "10", Max = "500", Label = "Settlement window" },
            new ParamSpec { Name = "shortThresholdZ", Type = ParamType.Decimal, Default = "1.5", Min = "0.5", Max = "6", Step = "0.1", Label = "Short z-score threshold" },
            new ParamSpec { Name = "longThresholdZ", Type = ParamType.Decimal, Default = "1.5", Min = "0.5", Max = "6", Step = "0.1", Label = "Long z-score threshold" },
            new ParamSpec { Name = "minShortFunding", Type = ParamType.Decimal, Default = "0.00008", Min = "0", Max = "0.01", Step = "0.00001", Label = "Min short funding (raw)" },
            new ParamSpec { Name = "minLongFunding", Type = ParamType.Decimal, Default = "-0.00002", Min = "-0.01", Max = "0.01", Step = "0.00001", Label = "Max long funding (raw)" },
            new ParamSpec { Name = "minStdDev", Type = ParamType.Decimal, Default = "0.00003", Min = "0.000001", Max = "0.01", Step = "0.00001", Label = "Stddev floor (raw)" },
            new ParamSpec { Name = "roundTripFee", Type = ParamType.Decimal, Default = "0.001", Min = "0.00001", Max = "0.05", Step = "0.0001", Label = "Round-trip fee (raw)" },
            new ParamSpec { Name = "expectedHoldSettlements", Type = ParamType.Int, Default = "3", Min = "1", Max = "30", Label = "Expected hold settlements" },
            new ParamSpec { Name = "minShortCarryToFee", Type = ParamType.Decimal, Default = "0.20", Min = "0", Max = "10", Step = "0.05", Label = "Min short carry/fee ratio" },
            new ParamSpec { Name = "minLongCarryToFee", Type = ParamType.Decimal, Default = "0.05", Min = "0", Max = "10", Step = "0.05", Label = "Min long carry/fee ratio" },
        ],
        Factory = ctx => new FundingZScoreNode(ctx),
    };

    public void Evaluate(EvalContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        FundingRateUpdate? update = ctx.Services.Cache.FundingRate(_marketKey);
        if (update is null)
        {
            ctx.Set("zScore", 0m);
            ctx.Set("rateBps", 0m);
            ctx.Set("carryToFeeRatio", 0m);
            ctx.Set("crowdedLong", false);
            ctx.Set("crowdedShort", false);
            ctx.Set("ready", false);
            return;
        }

        if (update.EventTime.Value > _lastFundingEventTimeNanos)
        {
            _lastFundingEventTimeNanos = update.EventTime.Value;
            _lastRate = update.Rate;
            _samples.Enqueue(update.Rate);
            while (_samples.Count > _window)
            {
                _samples.Dequeue();
            }

            Recompute();
        }

        bool ready = _samples.Count >= _window;
        bool crowdedLong = ready
            && _lastZScore >= _shortThresholdZ
            && _lastRate >= _minShortFunding
            && _lastCarryToFee >= _minShortCarryToFee;
        bool crowdedShort = ready
            && _lastZScore <= -_longThresholdZ
            && _lastRate <= _minLongFunding
            && _lastCarryToFee >= _minLongCarryToFee;

        ctx.Set("zScore", _lastZScore);
        ctx.Set("rateBps", _lastRate * 10_000m);
        ctx.Set("carryToFeeRatio", _lastCarryToFee);
        ctx.Set("crowdedLong", crowdedLong);
        ctx.Set("crowdedShort", crowdedShort);
        ctx.Set("ready", ready);
    }

    public JsonElement SaveState() => JsonSerializer.SerializeToElement(new StoredState(
        _lastFundingEventTimeNanos,
        _lastRate.ToString(CultureInfo.InvariantCulture),
        _samples.Select(v => v.ToString(CultureInfo.InvariantCulture)).ToArray()));

    public void LoadState(JsonElement state)
    {
        _samples.Clear();
        _lastFundingEventTimeNanos = long.MinValue;
        _lastRate = 0m;
        _lastZScore = 0m;
        _lastCarryToFee = 0m;

        if (state.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        StoredState? stored = state.Deserialize<StoredState>();
        if (stored is null)
        {
            return;
        }

        _lastFundingEventTimeNanos = stored.LastFundingEventTimeNanos;
        if (decimal.TryParse(stored.LastRate, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal last))
        {
            _lastRate = last;
        }

        if (stored.Samples is not null)
        {
            foreach (string text in stored.Samples)
            {
                if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal value))
                {
                    _samples.Enqueue(value);
                }
            }

            while (_samples.Count > _window)
            {
                _samples.Dequeue();
            }
        }

        Recompute();
    }

    private void Recompute()
    {
        _lastCarryToFee = Math.Abs(_lastRate) * _expectedHoldSettlements / _roundTripFee;
        if (_samples.Count < _window)
        {
            _lastZScore = 0m;
            return;
        }

        decimal sum = 0m;
        foreach (decimal v in _samples)
        {
            sum += v;
        }

        decimal mean = sum / _samples.Count;
        decimal sumSq = 0m;
        foreach (decimal v in _samples)
        {
            decimal d = v - mean;
            sumSq += d * d;
        }

        decimal stdDev = DecimalSqrt(sumSq / _samples.Count);
        decimal denom = Math.Max(stdDev, _minStdDev);
        _lastZScore = (_lastRate - mean) / denom;
    }

    private static decimal DecimalSqrt(decimal x)
    {
        if (x <= 0m)
        {
            return 0m;
        }

        decimal current = (decimal)Math.Sqrt((double)x);
        if (current <= 0m)
        {
            current = x;
        }

        for (int i = 0; i < 12; i++)
        {
            decimal next = (current + x / current) / 2m;
            if (next == current)
            {
                break;
            }

            current = next;
        }

        return current;
    }

    private sealed record StoredState(long LastFundingEventTimeNanos, string LastRate, string[]? Samples);
}
