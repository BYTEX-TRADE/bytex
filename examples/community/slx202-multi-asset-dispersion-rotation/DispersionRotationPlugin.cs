// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.DispersionRotation;

public sealed class DispersionRotationPlugin : IPlugin, IStrategyProvider
{
    private const string StrategyName = "DispersionRotation";

    public string Id => "slx202.dispersion-rotation";
    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(StrategyName, "Multi-Asset Dispersion Rotation", "Allocate a volatility budget to positive excess momentum when three markets diverge.", null)];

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

    public Strategy Create(StrategyDefinition definition) => new DispersionRotationStrategy(ReadConfig(definition));

    private DispersionConfig ReadConfig(StrategyDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.ProviderId != Id || definition.Name != StrategyName || definition.Config is not null)
        {
            throw new ArgumentException($"Expected {Id}/{StrategyName} with a JSON payload.");
        }

        var config = definition.Payload.Deserialize<DispersionConfig>(BytexJson.Strict)
            ?? throw new JsonException("The strategy payload is required.");
        config.Validate();
        return config;
    }
}
