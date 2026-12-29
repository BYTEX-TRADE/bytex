using System.Globalization;
using Bytex.Core.Indicators;
using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>
/// Creates the built-in indicators by name ("SMA", "EMA", "RSI", ...) with string parameters.
/// </summary>
public sealed class BuiltinIndicatorFactory : IIndicatorFactory
{
    private static readonly Dictionary<string, Func<IReadOnlyDictionary<string, string>, IIndicator>> Builders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SMA"] = p => new SimpleMovingAverage(Int(p, "period", MovingAverage.DefaultPeriod), PriceTypeOf(p)),
        ["EMA"] = p => new ExponentialMovingAverage(Int(p, "period", MovingAverage.DefaultPeriod), PriceTypeOf(p)),
        ["WMA"] = p => new WeightedMovingAverage(Int(p, "period", MovingAverage.DefaultPeriod), PriceTypeOf(p)),
        ["DEMA"] = p => new DoubleExponentialMovingAverage(Int(p, "period", MovingAverage.DefaultPeriod), PriceTypeOf(p)),
        ["HMA"] = p => new HullMovingAverage(Int(p, "period", MovingAverage.DefaultPeriod), PriceTypeOf(p)),
        ["VWAP"] = _ => new VolumeWeightedAveragePrice(),
        ["RSI"] = p => new RelativeStrengthIndex(Int(p, "period", RelativeStrengthIndex.DefaultPeriod), PriceTypeOf(p)),
        ["MACD"] = p => new MovingAverageConvergenceDivergence(Int(p, "fast", MovingAverageConvergenceDivergence.DefaultFastPeriod), Int(p, "slow", MovingAverageConvergenceDivergence.DefaultSlowPeriod), Int(p, "signal", MovingAverageConvergenceDivergence.DefaultSignalPeriod), PriceTypeOf(p)),
        ["ROC"] = p => new RateOfChange(Int(p, "period", RateOfChange.DefaultPeriod), PriceTypeOf(p)),
        ["STOCH"] = p => new Stochastics(Int(p, "k", Stochastics.DefaultKPeriod), Int(p, "d", Stochastics.DefaultDPeriod)),
        ["OBV"] = _ => new OnBalanceVolume(),
        ["ATR"] = p => new AverageTrueRange(Int(p, "period", AverageTrueRange.DefaultPeriod)),
        ["BB"] = p => new BollingerBands(Int(p, "period", BollingerBands.DefaultPeriod), Dec(p, "k", BollingerBands.DefaultBandWidth), PriceTypeOf(p)),
        ["KC"] = p => new KeltnerChannel(Int(p, "period", KeltnerChannel.DefaultPeriod), Dec(p, "k", KeltnerChannel.DefaultBandWidth), Int(p, "atr", KeltnerChannel.DefaultAtrPeriod)),
        ["DC"] = p => new DonchianChannel(Int(p, "period", DonchianChannel.DefaultPeriod), Bool(p, "excludeCurrent", false)),
        ["ADX"] = p => new AverageDirectionalIndex(Int(p, "period", AverageDirectionalIndex.DefaultPeriod)),
        ["AROON"] = p => new AroonOscillator(Int(p, "period", AroonOscillator.DefaultPeriod)),
        ["ICHIMOKU"] = p => new Ichimoku(Int(p, "conversion", Ichimoku.DefaultConversionPeriod), Int(p, "base", Ichimoku.DefaultBasePeriod), Int(p, "spanB", Ichimoku.DefaultSpanBPeriod), p.ContainsKey("displacement") ? Int(p, "displacement", Ichimoku.DefaultBasePeriod) : null),
        ["SUPERTREND"] = p => new Supertrend(Int(p, "period", Supertrend.DefaultPeriod), Dec(p, "multiplier", Supertrend.DefaultMultiplier)),
        ["PSAR"] = p => new ParabolicSar(Dec(p, "step", ParabolicSar.DefaultStep), Dec(p, "maximum", ParabolicSar.DefaultMaximum)),
        ["CCI"] = p => new CommodityChannelIndex(Int(p, "period", CommodityChannelIndex.DefaultPeriod)),
        ["MFI"] = p => new MoneyFlowIndex(Int(p, "period", MoneyFlowIndex.DefaultPeriod)),
        ["CMO"] = p => new ChandeMomentumOscillator(Int(p, "period", ChandeMomentumOscillator.DefaultPeriod), PriceTypeOf(p)),
        ["LINREG"] = p => new LinearRegression(Int(p, "period", LinearRegression.DefaultPeriod), PriceTypeOf(p)),
        ["BOOKIMB"] = p => new BookImbalance(Int(p, "levels", BookImbalance.DefaultLevels)),
    };

    public IReadOnlyList<string> Names => Builders.Keys.ToList();

    public IIndicator Create(string name, IReadOnlyDictionary<string, string> parameters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!Builders.TryGetValue(name, out Func<IReadOnlyDictionary<string, string>, IIndicator>? builder))
        {
            throw new ArgumentException($"Unknown indicator '{name}'.", nameof(name));
        }

        return builder(parameters ?? new Dictionary<string, string>());
    }

    // A parameter that is absent takes the conventional default; one that is present but unreadable is refused.
    // Falling back on a misread value builds a different indicator from the one the configuration named - a period
    // of "7.5" quietly becoming 20, a priceType of "bidd" becoming last - and nothing downstream can tell, because
    // the indicator it got is a perfectly good one. It is just not the one that was asked for.
    private static int Int(IReadOnlyDictionary<string, string> p, string key, int fallback) =>
        !p.TryGetValue(key, out string? v) ? fallback
        : int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) ? i
        : throw new ArgumentException($"Indicator parameter '{key}' is '{v}', which is not a whole number.", key);

    private static bool Bool(IReadOnlyDictionary<string, string> p, string key, bool fallback) =>
        !p.TryGetValue(key, out string? v) ? fallback
        : bool.TryParse(v, out bool b) ? b
        : throw new ArgumentException($"Indicator parameter '{key}' is '{v}', which is not true or false.", key);

    private static decimal Dec(IReadOnlyDictionary<string, string> p, string key, decimal fallback) =>
        !p.TryGetValue(key, out string? v) ? fallback
        : decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal d) ? d
        : throw new ArgumentException($"Indicator parameter '{key}' is '{v}', which is not a number.", key);

    private static PriceType PriceTypeOf(IReadOnlyDictionary<string, string> p)
    {
        if (!p.TryGetValue("priceType", out string? v))
        {
            return PriceType.Last;
        }

        // IsDefined as well as TryParse: the parse accepts any number, so "99" would otherwise become a price type
        // no quote carries.
        return Enum.TryParse(v, true, out PriceType t) && Enum.IsDefined(t)
            ? t
            : throw new ArgumentException($"Indicator parameter 'priceType' is '{v}', which is not a price type.", "priceType");
    }
}
