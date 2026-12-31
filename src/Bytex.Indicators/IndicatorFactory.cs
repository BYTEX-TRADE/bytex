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

        // Parameter names match case-insensitively, like the indicator name itself: a caller
        // writing "Period" means the period, and silently building at the default instead would
        // trade on a number nobody asked for. Keys an indicator does not know stay ignored, so
        // one dictionary can serve every indicator.
        Dictionary<string, string> normalized = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, string value) in parameters ?? new Dictionary<string, string>())
        {
            if (!normalized.TryAdd(key, value))
            {
                throw new ArgumentException($"Duplicate parameter '{key}' for indicator '{name}'.", key);
            }
        }

        return builder(normalized);
    }

    private static int Int(IReadOnlyDictionary<string, string> p, string key, int fallback) =>
        !p.TryGetValue(key, out string? v) ? fallback :
            int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) ? i : throw Invalid(key);

    private static bool Bool(IReadOnlyDictionary<string, string> p, string key, bool fallback) =>
        !p.TryGetValue(key, out string? v) ? fallback : bool.TryParse(v, out bool b) ? b : throw Invalid(key);

    private static decimal Dec(IReadOnlyDictionary<string, string> p, string key, decimal fallback) =>
        !p.TryGetValue(key, out string? v) ? fallback :
            decimal.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal d) ? d : throw Invalid(key);

    private static PriceType PriceTypeOf(IReadOnlyDictionary<string, string> p) =>
        !p.TryGetValue("priceType", out string? v) ? PriceType.Last :
            Enum.TryParse(v, true, out PriceType t) && Enum.IsDefined(t) && t.ToString().Equals(v, StringComparison.OrdinalIgnoreCase)
                ? t : throw Invalid("priceType");

    private static ArgumentException Invalid(string key) => new($"Invalid value for indicator parameter '{key}'.", key);
}
