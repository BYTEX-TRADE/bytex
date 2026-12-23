// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.OrderbookImbalance;

public sealed class OrderbookImbalancePlugin : IPlugin, IStrategyProvider
{
    private const string Name = "DepthContinuation";
    public string Id => "slx202.orderbook-imbalance";
    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(Name, "Depth continuation", "Follow a price excursion confirmed by depth and aggressive flow.", null)];

    public ValidationResult Validate(StrategyDefinition definition)
    {
        try
        {
            Parse(definition).Validate();
            return ValidationResult.Valid;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException or InvalidOperationException)
        {
            return ValidationResult.Invalid(ex.Message);
        }
    }

    public Strategy Create(StrategyDefinition definition) => new OrderbookImbalanceStrategy(Parse(definition));

    private OrderbookImbalanceConfig Parse(StrategyDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.ProviderId != Id || definition.Name != Name || definition.Config is not null)
        {
            throw new ArgumentException($"Use {Id}/{Name} and place all settings in payload.");
        }

        return definition.Payload.Deserialize<OrderbookImbalanceConfig>(BytexJson.Strict)
            ?? throw new JsonException("Missing strategy payload.");
    }
}
