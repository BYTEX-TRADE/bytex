// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.KrakenMomentum;

public sealed class KrakenHourlyFundingPlugin : IPlugin, IStrategyProvider
{
    public string Id => "slx202.kraken-hourly-funding-momentum";
    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(nameof(KrakenHourlyFundingStrategy), "Kraken hourly funding momentum",
            "Follow four-hour PF_XBTUSD breakouts confirmed by changes in hourly funding.", null)];

    public Strategy Create(StrategyDefinition definition) => new KrakenHourlyFundingStrategy(Read(definition));

    public ValidationResult Validate(StrategyDefinition definition)
    {
        try
        {
            Read(definition).Validate();
            return ValidationResult.Valid;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or FormatException or OverflowException)
        {
            return ValidationResult.Invalid(error.Message);
        }
    }

    private static KrakenHourlyFundingConfig Read(StrategyDefinition definition)
    {
        if (definition.Name != nameof(KrakenHourlyFundingStrategy) || definition.Config != null ||
            definition.Payload.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("KrakenHourlyFundingStrategy requires a single configuration in payload.");
        }

        return definition.Payload.Deserialize<KrakenHourlyFundingConfig>(BytexJson.Strict)!;
    }
}
