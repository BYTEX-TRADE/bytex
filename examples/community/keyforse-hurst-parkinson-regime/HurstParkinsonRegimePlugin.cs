using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Keyforse.HurstParkinsonRegime;

/// <summary>
/// BYTEX plugin registering <see cref="HurstParkinsonRegimeStrategy"/> under provider id <c>keyforse.hurst-parkinson-regime</c>.
/// </summary>
public sealed class HurstParkinsonRegimePlugin : IPlugin
{
    public const string PluginId = "keyforse.hurst-parkinson-regime";

    /// <inheritdoc />
    public string Id => PluginId;

    /// <inheritdoc />
    public string Version => "1.0.0";

    /// <inheritdoc />
    public void Register(IPluginRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.AddStrategyProvider(new HurstParkinsonRegimeStrategyProvider());
    }
}

/// <summary>
/// Strategy provider constructing <see cref="HurstParkinsonRegimeStrategy"/> from JSON backtest/live configurations.
/// </summary>
public sealed class HurstParkinsonRegimeStrategyProvider : IStrategyProvider
{
    public const string ProviderId = "keyforse.hurst-parkinson-regime";

    /// <inheritdoc />
    public string Id => ProviderId;

    /// <inheritdoc />
    public IReadOnlyList<StrategyDescriptor> Describe() =>
    [
        new StrategyDescriptor(
            "hurst-parkinson-regime",
            "Hurst-Parkinson Variance-Ratio Regime Strategy",
            "Regime-adaptive strategy switching between trend momentum and mean reversion using Lo-MacKinlay Variance Ratio (implied Hurst) and Parkinson volatility.",
            null)
    ];

    /// <inheritdoc />
    public ValidationResult Validate(StrategyDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        try
        {
            HurstParkinsonRegimeConfig config = ParseConfig(definition);
            IReadOnlyList<string> errors = config.Validate();
            return errors.Count == 0
                ? ValidationResult.Valid
                : ValidationResult.Invalid(errors.ToArray());
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or InvalidOperationException)
        {
            return ValidationResult.Invalid(ex.Message);
        }
    }

    /// <inheritdoc />
    public Strategy Create(StrategyDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return new HurstParkinsonRegimeStrategy(ParseConfig(definition));
    }

    /// <summary>
    /// Parses a <see cref="StrategyDefinition"/> payload into a <see cref="HurstParkinsonRegimeConfig"/>.
    /// </summary>
    public static HurstParkinsonRegimeConfig ParseConfig(StrategyDefinition definition)
    {
        JsonElement p = definition.Payload;
        if (p.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("Strategy payload must be a JSON object.");
        }

        string marketKeyText = ReadRequiredString(p, "marketKey");
        string candleSeriesText = ReadRequiredString(p, "candleSeries");
        if (!MarketKey.TryParse(marketKeyText, out MarketKey marketKey))
        {
            throw new FormatException($"Invalid marketKey '{marketKeyText}'.");
        }

        if (!CandleSeries.TryParse(candleSeriesText, out CandleSeries candleSeries))
        {
            throw new FormatException($"Invalid candleSeries '{candleSeriesText}'.");
        }

        StrategyId? strategyId = definition.Config?.StrategyId;
        if (strategyId is null && p.TryGetProperty("strategyId", out JsonElement idEl) && idEl.ValueKind == JsonValueKind.String)
        {
            string? idText = idEl.GetString();
            if (!string.IsNullOrWhiteSpace(idText))
            {
                strategyId = new StrategyId(idText);
            }
        }

        HurstParkinsonRegimeConfig defaults = new() { MarketKey = marketKey, CandleSeries = candleSeries };

        return new HurstParkinsonRegimeConfig
        {
            StrategyId = strategyId ?? new StrategyId("HurstParkinson-001"),
            MarketKey = marketKey,
            CandleSeries = candleSeries,
            VarianceWindow = ReadInt(p, "varianceWindow", defaults.VarianceWindow),
            VarianceLagQ = ReadInt(p, "varianceLagQ", defaults.VarianceLagQ),
            ParkinsonPeriod = ReadInt(p, "parkinsonPeriod", defaults.ParkinsonPeriod),
            TrendVrThreshold = ReadDouble(p, "trendVrThreshold", defaults.TrendVrThreshold),
            RevertVrThreshold = ReadDouble(p, "revertVrThreshold", defaults.RevertVrThreshold),
            TrendMomentumMult = ReadDouble(p, "trendMomentumMult", defaults.TrendMomentumMult),
            RevertStretchMult = ReadDouble(p, "revertStretchMult", defaults.RevertStretchMult),
            MinCloseLocation = ReadDouble(p, "minCloseLocation", defaults.MinCloseLocation),
            RiskFraction = ReadDecimal(p, "riskFraction", defaults.RiskFraction),
            StopParkinsonMult = ReadDecimal(p, "stopParkinsonMult", defaults.StopParkinsonMult),
            TrailParkinsonMult = ReadDecimal(p, "trailParkinsonMult", defaults.TrailParkinsonMult),
            TakeProfitR = ReadDecimal(p, "takeProfitR", defaults.TakeProfitR),
            BreakevenR = ReadDecimal(p, "breakevenR", defaults.BreakevenR),
            MinOrderQty = ReadDecimal(p, "minOrderQty", defaults.MinOrderQty),
            MaxOrderQty = ReadDecimal(p, "maxOrderQty", defaults.MaxOrderQty),
            MaxHoldBars = ReadInt(p, "maxHoldBars", defaults.MaxHoldBars),
            CooldownBars = ReadInt(p, "cooldownBars", defaults.CooldownBars),
            MaxDailyLossFraction = ReadDecimal(p, "maxDailyLossFraction", defaults.MaxDailyLossFraction),
        };
    }

    private static string ReadRequiredString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out JsonElement el) || el.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(el.GetString()))
        {
            throw new InvalidOperationException($"Missing required string property '{name}'.");
        }

        return el.GetString()!;
    }

    private static int ReadInt(JsonElement obj, string name, int fallback) =>
        obj.TryGetProperty(name, out JsonElement el) ? el.GetInt32() : fallback;

    private static double ReadDouble(JsonElement obj, string name, double fallback) =>
        obj.TryGetProperty(name, out JsonElement el) ? el.GetDouble() : fallback;

    private static decimal ReadDecimal(JsonElement obj, string name, decimal fallback) =>
        obj.TryGetProperty(name, out JsonElement el) ? el.GetDecimal() : fallback;
}
