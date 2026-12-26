using Bytex.Core.Plugins;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;
using System.Text.Json;

namespace EntropyGate;

public sealed class EntropyGatePlugin : IPlugin
{
    public string Id => "doctorlight0.entropy-gate";

    public string Version => typeof(EntropyGatePlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
        registry.AddStrategyProvider(new EntropyGateStrategyProvider());
    }
}

public sealed class EntropyGateStrategyProvider : IStrategyProvider
{
    public const string ProviderId = "entropy-gate";

    public string Id => ProviderId;

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new StrategyDescriptor("entropy-gate", "Entropy Gate", null, null)];

    public ValidationResult Validate(StrategyDefinition definition)
    {
        JsonElement payload = definition.Payload;
        return payload.TryGetProperty("marketKey", out _) &&
               payload.TryGetProperty("candleSeries", out _)
            ? ValidationResult.Valid
            : ValidationResult.Invalid("marketKey and candleSeries are required");
    }

    public Strategy Create(StrategyDefinition definition)
    {
        JsonElement p = definition.Payload;
        EntropyGateVariant variant = p.TryGetProperty("variant", out JsonElement variantValue)
            ? Enum.Parse<EntropyGateVariant>(variantValue.GetString()!, ignoreCase: true)
            : EntropyGateVariant.EntropyFilter;

        var config = new EntropyGateConfig
        {
            StrategyId = p.TryGetProperty("strategyId", out JsonElement strategyId)
                ? new StrategyId(strategyId.GetString()!)
                : null,
            MarketKey = MarketKey.Parse(p.GetProperty("marketKey").GetString()!),
            CandleSeries = CandleSeries.Parse(p.GetProperty("candleSeries").GetString()!),
            Variant = variant,
            AtrPeriod = p.TryGetProperty("atrPeriod", out JsonElement atrPeriod) ? atrPeriod.GetInt32() : 14,
            EntropyLookback = p.TryGetProperty("entropyLookback", out JsonElement entropyLookback) ? entropyLookback.GetInt32() : 48,
            EmbeddingDimension = p.TryGetProperty("embeddingDimension", out JsonElement embeddingDimension) ? embeddingDimension.GetInt32() : 3,
            Delay = p.TryGetProperty("delay", out JsonElement delay) ? delay.GetInt32() : 1,
            EntropyThreshold = p.TryGetProperty("entropyThreshold", out JsonElement entropyThreshold) ? entropyThreshold.GetDouble() : 0.65,
            MomentumLookback = p.TryGetProperty("momentumLookback", out JsonElement momentumLookback) ? momentumLookback.GetInt32() : 24,
            RiskFraction = p.TryGetProperty("riskFraction", out JsonElement riskFraction) ? riskFraction.GetDecimal() : 0.005m,
            StopAtrMultiple = p.TryGetProperty("stopAtrMultiple", out JsonElement stopAtrMultiple) ? stopAtrMultiple.GetDecimal() : 2m,
            DailyLossFraction = p.TryGetProperty("dailyLossFraction", out JsonElement dailyLossFraction) ? dailyLossFraction.GetDecimal() : 0.01m,
            PersistenceBars = p.TryGetProperty("persistenceBars", out JsonElement persistenceBars) ? persistenceBars.GetInt32() : 3,
        };

        return new EntropyGate(config);
    }
}
