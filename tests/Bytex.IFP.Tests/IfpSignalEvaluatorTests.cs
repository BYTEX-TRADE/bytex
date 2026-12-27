using Bytex.Community.IFP;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.IFP.Tests;

public sealed class IfpSignalEvaluatorTests
{
    private static readonly CandleSeries Series = new(MarketKey.Parse("bx-market:v2/SIM/BTCUSDT-PERP"), new SamplingRule(60, SamplingMethod.Minute, PriceType.Last));
    private const int CurrentIndex = 30;

    [Fact]
    public void Returns_long_for_all_completed_long_conditions()
    {
        IfpSignalResult result = IfpSignalEvaluator.Evaluate(Input(130m, 120m, 110m, 55m, Bullish()));
        Assert.Equal(IfpSignal.Long, result.Signal);
        Assert.Empty(result.LongRejections);
    }

    [Fact]
    public void Returns_short_for_all_completed_short_conditions()
    {
        IfpSignalResult result = IfpSignalEvaluator.Evaluate(Input(170m, 180m, 175m, 45m, Bearish(), previousHigh: 172m, previousLow: 171m));
        Assert.Equal(IfpSignal.Short, result.Signal);
        Assert.Empty(result.ShortRejections);
    }

    [Fact]
    public void Rejects_close_inside_cloud()
    {
        IfpSignalResult result = IfpSignalEvaluator.Evaluate(Input(130m, 135m, 125m, 55m, Bullish()));
        Assert.Equal(IfpSignal.NoTrade, result.Signal);
        Assert.Contains(IfpSignalRejection.CloseNotAboveCloud, result.LongRejections);
        Assert.Contains(IfpSignalRejection.CloseNotBelowCloud, result.ShortRejections);
    }

    [Fact]
    public void Rejects_impulse_invalidated_by_a_confirmed_structure_break()
    {
        FibonacciImpulse impulse = Bullish();
        ConfirmedFractal invalidatingLow = new(FractalKind.Low, 23, 99m, 28);
        IfpSignalResult result = IfpSignalEvaluator.Evaluate(Input(130m, 120m, 110m, 55m, impulse, [invalidatingLow]));
        Assert.Equal(IfpSignal.NoTrade, result.Signal);
        Assert.Contains(IfpSignalRejection.ImpulseInvalidated, result.LongRejections);
    }

    [Fact]
    public void Rejects_close_outside_retracement_zone()
    {
        IfpSignalResult result = IfpSignalEvaluator.Evaluate(Input(150m, 140m, 110m, 55m, Bullish()));
        Assert.Equal(IfpSignal.NoTrade, result.Signal);
        Assert.Contains(IfpSignalRejection.CloseOutsideRetracementZone, result.LongRejections);
    }

    [Fact]
    public void Rejects_long_when_rsi_is_not_above_fifty()
    {
        IfpSignalResult result = IfpSignalEvaluator.Evaluate(Input(130m, 120m, 110m, 50m, Bullish()));
        Assert.Equal(IfpSignal.NoTrade, result.Signal);
        Assert.Contains(IfpSignalRejection.RsiNotAboveThreshold, result.LongRejections);
    }

    [Fact]
    public void Rejects_long_without_close_above_previous_high()
    {
        IfpSignalResult result = IfpSignalEvaluator.Evaluate(Input(130m, 120m, 110m, 55m, Bullish(), previousHigh: 130m));
        Assert.Equal(IfpSignal.NoTrade, result.Signal);
        Assert.Contains(IfpSignalRejection.BreakoutNotConfirmed, result.LongRejections);
    }

    [Fact]
    public void Rejects_indicator_warmup_with_diagnostics()
    {
        IfpSignalInput input = Input(130m, 120m, 110m, 55m, Bullish()) with { IchimokuReady = false, RsiReady = false, CloudTop = null, CloudBottom = null, Rsi = null };
        IfpSignalResult result = IfpSignalEvaluator.Evaluate(input);
        Assert.Equal(IfpSignal.NoTrade, result.Signal);
        Assert.Contains(IfpSignalRejection.IchimokuWarmingUp, result.LongRejections);
        Assert.Contains(IfpSignalRejection.RsiWarmingUp, result.LongRejections);
        Assert.Contains(IfpSignalRejection.IchimokuWarmingUp, result.ShortRejections);
        Assert.Contains(IfpSignalRejection.RsiWarmingUp, result.ShortRejections);
    }

    [Fact]
    public void Cannot_emit_simultaneous_directions_at_the_rsi_boundary()
    {
        IfpSignalResult result = IfpSignalEvaluator.Evaluate(Input(130m, 120m, 110m, 50m, Bullish()));
        Assert.Equal(IfpSignal.NoTrade, result.Signal);
        Assert.Contains(IfpSignalRejection.RsiNotAboveThreshold, result.LongRejections);
        Assert.Contains(IfpSignalRejection.RsiNotBelowThreshold, result.ShortRejections);
    }

    private static IfpSignalInput Input(decimal close, decimal cloudTop, decimal cloudBottom, decimal rsi,
        FibonacciImpulse impulse, IReadOnlyList<ConfirmedFractal>? laterSwings = null, decimal previousHigh = 129m, decimal previousLow = 127m)
    {
        Bar previous = Bar(128m, previousHigh, previousLow, 1);
        Bar current = Bar(close, close + 1m, close - 1m, 2);
        return new(current, previous, CurrentIndex, true, cloudTop, cloudBottom, true, rsi, impulse, laterSwings);
    }

    private static Bar Bar(decimal close, decimal high, decimal low, long second) =>
        new(Series, new(close, 1), new(high, 1), new(low, 1), new(close, 1), new(1m, 3), UnixNanos.FromSeconds(second), UnixNanos.FromSeconds(second));

    private static FibonacciImpulse Bullish() => new(ImpulseDirection.Bullish,
        new(FractalKind.Low, 1, 100m, 6), new(FractalKind.High, 12, 200m, 17));

    private static FibonacciImpulse Bearish() => new(ImpulseDirection.Bearish,
        new(FractalKind.High, 1, 200m, 6), new(FractalKind.Low, 12, 100m, 17));
}
