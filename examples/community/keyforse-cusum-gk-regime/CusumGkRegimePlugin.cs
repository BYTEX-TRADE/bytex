using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Keyforse.CusumGkRegime;

/// <summary>
/// BYTEX plugin registering <see cref="CusumGkRegimeStrategy"/> under provider id <c>keyforse.cusum-gk-regime</c>.
/// </summary>
public sealed class CusumGkRegimePlugin : IPlugin
{
    public const string PluginId = "keyforse.cusum-gk-regime";

    /// <inheritdoc />
    public string Id => PluginId;

    /// <inheritdoc />
    public string Version => "1.0.0";

    /// <inheritdoc />
    public void Register(IPluginRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.AddStrategyProvider(new CusumGkRegimeStrategyProvider());
    }
}

/// <summary>
/// Strategy provider constructing <see cref="CusumGkRegimeStrategy"/> from JSON backtest/live configurations.
/// </summary>
public sealed class CusumGkRegimeStrategyProvider : IStrategyProvider
{
    public const string ProviderId = "keyforse.cusum-gk-regime";

    /// <inheritdoc />
    public string Id => ProviderId;

    /// <inheritdoc />
    public IReadOnlyList<StrategyDescriptor> Describe() =>
    [
        new StrategyDescriptor(
            "cusum-gk-regime",
            "CUSUM Garman-Klass Regime Breakout",
            "Long-only structural-break strategy using Page's two-sided CUSUM detector and Garman-Klass OHLC volatility ratio.",
            null)
    ];

    /// <inheritdoc />
    public ValidationResult Validate(StrategyDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        try
        {
            CusumGkRegimeConfig config = ParseConfig(definition);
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
        return new CusumGkRegimeStrategy(ParseConfig(definition));
    }

    /// <summary>
    /// Parses a <see cref="StrategyDefinition"/> payload into a <see cref="CusumGkRegimeConfig"/>.
    /// </summary>
    public static CusumGkRegimeConfig ParseConfig(StrategyDefinition definition)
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

        CusumGkRegimeConfig defaults = new() { MarketKey = marketKey, CandleSeries = candleSeries };

        return new CusumGkRegimeConfig
        {
            StrategyId = strategyId ?? new StrategyId("CusumGkRegime-001"),
            MarketKey = marketKey,
            CandleSeries = candleSeries,
            ShortVolPeriod = ReadInt(p, "shortVolPeriod", defaults.ShortVolPeriod),
            LongVolPeriod = ReadInt(p, "longVolPeriod", defaults.LongVolPeriod),
            CusumDriftK = ReadDouble(p, "cusumDriftK", defaults.CusumDriftK),
            EntryThresholdH = ReadDouble(p, "entryThresholdH", defaults.EntryThresholdH),
            ExitThresholdH = ReadDouble(p, "exitThresholdH", defaults.ExitThresholdH),
            MaxOppositeCusum = ReadDouble(p, "maxOppositeCusum", defaults.MaxOppositeCusum),
            MinVolRatio = ReadDouble(p, "minVolRatio", defaults.MinVolRatio),
            MaxVolRatio = ReadDouble(p, "maxVolRatio", defaults.MaxVolRatio),
            CompressionThreshold = ReadDouble(p, "compressionThreshold", defaults.CompressionThreshold),
            CompressionLookback = ReadInt(p, "compressionLookback", defaults.CompressionLookback),
            MinCloseLocation = ReadDouble(p, "minCloseLocation", defaults.MinCloseLocation),
            RiskFraction = ReadDecimal(p, "riskFraction", defaults.RiskFraction),
            StopGkMult = ReadDecimal(p, "stopGkMult", defaults.StopGkMult),
            TrailGkMult = ReadDecimal(p, "trailGkMult", defaults.TrailGkMult),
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
