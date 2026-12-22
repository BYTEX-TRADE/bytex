using System.Text.Json;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Astrorehan.EthBtcPairsSpread;

public sealed class PairsSpreadPlugin : IPlugin, IStrategyProvider
{
    public string Id => "astrorehan.eth-btc-pairs-spread";
    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(nameof(PairsSpread), "ETH/BTC pairs spread", "Four-hour Bybit perpetual log-spread reversion.", null)];

    public ValidationResult Validate(StrategyDefinition definition)
    {
        if (definition.Name != nameof(PairsSpread))
        {
            return ValidationResult.Invalid("Expected PairsSpread.");
        }

        try
        {
            ReadConfig(definition).Validate();
            return ValidationResult.Valid;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            return ValidationResult.Invalid(e.Message);
        }
    }

    public Strategy Create(StrategyDefinition definition) => new PairsSpread(ReadConfig(definition));

    private static PairsSpreadConfig ReadConfig(StrategyDefinition definition) =>
        definition.Payload.Deserialize<PairsSpreadConfig>(BytexJson.Strict)
        ?? throw new JsonException("A pairs spread configuration is required.");
}
