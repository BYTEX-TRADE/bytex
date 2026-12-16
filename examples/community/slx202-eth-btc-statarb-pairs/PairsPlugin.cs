// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.EthBtcPairs;

public sealed class PairsPlugin : IPlugin, IStrategyProvider
{
    public string Id => "slx202.eth-btc-statarb-pairs";
    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(nameof(EthBtcPairs), "ETH/BTC perpetual pairs", "Trade deviations in the four-hour log ratio with opposite USDT notionals.", null)];

    public ValidationResult Validate(StrategyDefinition definition)
    {
        try
        {
            Read(definition).Validate();
            return ValidationResult.Valid;
        }
        catch (Exception error) when (error is ArgumentException or JsonException)
        {
            return ValidationResult.Invalid(error.Message);
        }
    }

    public Strategy Create(StrategyDefinition definition) => new EthBtcPairs(Read(definition));

    private static EthBtcPairsConfig Read(StrategyDefinition definition)
    {
        if (definition.Name != nameof(EthBtcPairs) || definition.Config is not null ||
            definition.Payload.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("EthBtcPairs requires a single payload object.");
        }

        return definition.Payload.Deserialize<EthBtcPairsConfig>(BytexJson.Strict)!;
    }
}
