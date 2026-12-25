using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.PerpHurstRegime;

internal sealed record AdapterConfig : StrategyConfig
{
    public required CandleSeries Hourly { get; init; }
    public required CandleSeries FourHourly { get; init; }
    public required decimal RiskBudgetUsdt { get; init; }
    public required decimal ExposureCapUsdt { get; init; }
    public required long FlattenAt { get; init; }
}

public sealed class Plugin : IPlugin, IStrategyProvider
{
    public string Id => "slx202.perp-mtf-hurst";
    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(Id, "ETH Dual-Clock Variance-Ratio Regime Adapter",
            "Hourly persistence selects a four-hour range break or a one-hour exhaustion fade.", null)];

    public Strategy Create(StrategyDefinition definition) => new RegimeAdapter(Parse(definition.Payload));

    public ValidationResult Validate(StrategyDefinition definition)
    {
        try
        {
            Parse(definition.Payload);
            return ValidationResult.Valid;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or FormatException or OverflowException)
        {
            return ValidationResult.Invalid(e.Message);
        }
    }

    private static AdapterConfig Parse(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object ||
            payload.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != payload.GetPropertyCount())
        {
            throw new JsonException("Expected an object with unique settings.");
        }

        AdapterConfig config = payload.Deserialize<AdapterConfig>(BytexJson.Strict)
            ?? throw new JsonException("Missing adapter settings.");
        if (config.StrategyId is null || config.OmsType != OmsType.Netting ||
            config.Hourly != CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/1/last/provider") ||
            config.FourHourly != CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/4/last/provider"))
        {
            throw new ArgumentException("Use a strategy ID, netting OMS and the Binance ETH perpetual 1h and 4h last-price feeds.");
        }

        if (config.RiskBudgetUsdt <= 0 || config.RiskBudgetUsdt >= config.ExposureCapUsdt ||
            config.FlattenAt <= 0 || config.FlattenAt % UnixNanos.NanosPerHour != 0)
        {
            throw new ArgumentException("Require 0 < risk budget < exposure cap and an hourly UTC cutoff in nanoseconds.");
        }

        return config;
    }
}
