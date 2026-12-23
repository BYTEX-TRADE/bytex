// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.BybitCarry;

public sealed class BybitFundingCarryPlugin : IPlugin, IStrategyProvider
{
    public string Id => "slx202.bybit-funding-carry";
    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(nameof(BybitFundingCarry), "Bybit BTC funding carry", "Fade crowded funding when price confirms the receiving side.", null)];

    public Strategy Create(StrategyDefinition definition) => new BybitFundingCarry(Parse(definition));

    public ValidationResult Validate(StrategyDefinition definition)
    {
        try
        {
            Parse(definition).Validate();
            return ValidationResult.Valid;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            return ValidationResult.Invalid(error.Message);
        }
    }

    private static BybitFundingCarryConfig Parse(StrategyDefinition definition)
    {
        if (definition.Name != nameof(BybitFundingCarry) || definition.Config != null ||
            definition.Payload.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("BybitFundingCarry requires a single payload object.");
        }

        return definition.Payload.Deserialize<BybitFundingCarryConfig>(BytexJson.Strict)!;
    }
}
