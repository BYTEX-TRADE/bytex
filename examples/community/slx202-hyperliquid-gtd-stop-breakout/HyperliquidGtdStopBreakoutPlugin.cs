// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202;

public sealed class HyperliquidGtdStopBreakoutPlugin : IPlugin, IStrategyProvider
{
    public string Id => "slx202.hyperliquid-gtd-stop-breakout";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(nameof(HyperliquidGtdStopBreakout), "Hyperliquid GTD breakout",
            "Rest a time-limited stop beyond a compressed BTC range on the side receiving funding.", null)];

    public ValidationResult Validate(StrategyDefinition definition)
    {
        try
        {
            Parse(definition).Validate();
            return ValidationResult.Valid;
        }
        catch (Exception error) when (error is ArgumentException or JsonException or FormatException)
        {
            return ValidationResult.Invalid(error.Message);
        }
    }

    public Strategy Create(StrategyDefinition definition) => new HyperliquidGtdStopBreakout(Parse(definition));

    private static HyperliquidGtdStopBreakoutConfig Parse(StrategyDefinition definition)
    {
        if (definition.Name != nameof(HyperliquidGtdStopBreakout) || definition.Config is not null
            || definition.Payload.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Supply a HyperliquidGtdStopBreakout payload.");
        }

        return definition.Payload.Deserialize<HyperliquidGtdStopBreakoutConfig>(BytexJson.Strict)!;
    }
}
