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
        ["ICHIMOKU"] = p =>
        {
            int basePeriod = Int(p, "base", Ichimoku.DefaultBasePeriod);
            return new Ichimoku(
                Int(p, "conversion", Ichimoku.DefaultConversionPeriod),
                basePeriod,
                Int(p, "spanB", Ichimoku.DefaultSpanBPeriod),
                p.ContainsKey("displacement") ? Int(p, "displacement", basePeriod) : null);
        },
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

    private const NumberStyles DecimalStyle =
        NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

    private static int Int(IReadOnlyDictionary<string, string> p, string key, int fallback)
    {
        if (!p.TryGetValue(key, out string? v))
        {
            return fallback;
        }

        if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i))
        {
            return i;
        }

        throw new ArgumentException($"Invalid integer parameter '{key}': '{v}'.", nameof(p));
    }

    private static bool Bool(IReadOnlyDictionary<string, string> p, string key, bool fallback)
    {
        if (!p.TryGetValue(key, out string? v))
        {
            return fallback;
        }

        if (bool.TryParse(v, out bool b))
        {
            return b;
        }

        throw new ArgumentException($"Invalid boolean parameter '{key}': '{v}'.", nameof(p));
    }

    private static decimal Dec(IReadOnlyDictionary<string, string> p, string key, decimal fallback)
    {
        if (!p.TryGetValue(key, out string? v))
        {
            return fallback;
        }

        if (decimal.TryParse(v, DecimalStyle, CultureInfo.InvariantCulture, out decimal d))
        {
            return d;
        }

        throw new ArgumentException($"Invalid decimal parameter '{key}': '{v}'. Use invariant dot-decimal format.", nameof(p));
    }

    private static PriceType PriceTypeOf(IReadOnlyDictionary<string, string> p)
    {
        if (!p.TryGetValue("priceType", out string? v))
        {
            return PriceType.Last;
        }

        // PriceType names are single choices. Enum.TryParse would combine "Bid, Ask" into Mid.
        if (v is not null && !v.Contains(',')
            && !int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
            && Enum.TryParse(v, ignoreCase: true, out PriceType t)
            && Enum.IsDefined(t))
        {
            return t;
        }

        throw new ArgumentException($"Invalid priceType parameter '{v}'.", nameof(p));
    }
}
