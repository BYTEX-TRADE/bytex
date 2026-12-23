// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.AdaptiveLiquidityTwap;

public sealed class AdaptiveLiquidityTwapPlugin : IPlugin, IStrategyProvider
{
    private const string StrategyName = "AdaptiveLiquidityTwap";

    public string Id => "slx202.adaptive-liquidity-twap";
    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(StrategyName, "Adaptive Liquidity TWAP Execution", "Work a spot parent in time slots with a volatility and liquidity test before each quote.", null)];

    public ValidationResult Validate(StrategyDefinition definition)
    {
        try
        {
            _ = ReadConfig(definition);
            return ValidationResult.Valid;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or FormatException or OverflowException)
        {
            return ValidationResult.Invalid(ex.Message);
        }
    }

    public Strategy Create(StrategyDefinition definition) => new AdaptiveLiquidityTwapStrategy(ReadConfig(definition));

    private TwapConfig ReadConfig(StrategyDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.ProviderId != Id || definition.Name != StrategyName || definition.Config is not null)
        {
            throw new ArgumentException($"Expected {Id}/{StrategyName} with a JSON payload.");
        }

        var config = definition.Payload.Deserialize<TwapConfig>(BytexJson.Strict)
            ?? throw new JsonException("The strategy payload is required.");
        config.Validate();
        return config;
    }
}
