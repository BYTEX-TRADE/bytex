// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.PerpMtf;

/// <summary>A single named strategy with a strictly checked configuration payload.</summary>
public sealed class PerpMtfPlugin : IPlugin, IStrategyProvider
{
    public string Id => "slx202.perp-mtf-regime-trend";
    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(nameof(PerpMtfRegimeTrend), "ETH perpetual regime trend", "Hourly breakouts in confirmed four-hour trends.", null)];

    public ValidationResult Validate(StrategyDefinition definition)
    {
        try
        {
            ReadConfig(definition).Validate();
            return ValidationResult.Valid;
        }
        catch (Exception error) when (error is ArgumentException or JsonException)
        {
            return ValidationResult.Invalid(error.Message);
        }
    }

    public Strategy Create(StrategyDefinition definition) => new PerpMtfRegimeTrend(ReadConfig(definition));

    private static PerpMtfRegimeTrendConfig ReadConfig(StrategyDefinition definition)
    {
        if (definition.Name != nameof(PerpMtfRegimeTrend) || definition.Config is not null)
        {
            throw new ArgumentException("Use PerpMtfRegimeTrend and put all strategy settings in payload.");
        }

        if (definition.Payload.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("A configuration object is required.");
        }

        return definition.Payload.Deserialize<PerpMtfRegimeTrendConfig>(BytexJson.Strict)!;
    }
}
