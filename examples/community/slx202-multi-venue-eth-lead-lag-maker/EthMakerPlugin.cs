using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.MultiVenueEthMaker;

/// <summary>All monetary limits are per venue, in USDT. Relative prices are measured in bp.</summary>
internal sealed record MakerSettings : StrategyConfig
{
    public required CandleSeries Binance { get; init; }
    public required CandleSeries Okx { get; init; }
    public required int Lookback { get; init; }
    public required decimal EntryScore { get; init; }
    public required decimal MinGapBps { get; init; }
    public required decimal QuoteNotional { get; init; }
    public required decimal InventoryLimit { get; init; }
    public required int MaxAgeBars { get; init; }
    public required UnixNanos ReduceOnlyFrom { get; init; }
}

public sealed class EthMakerPlugin : IStrategyProvider, IPlugin
{
    private const string Name = "Multi-Venue ETH Lead-Lag Maker";

    public string Id => "slx202.eth-maker";

    public string Version => "1.0.1";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(Name, Name, "Quote the lagging ETH spot venue and manage its inventory locally.", null)];

    public ValidationResult Validate(StrategyDefinition definition)
    {
        try
        {
            _ = Settings(definition);
            return ValidationResult.Valid;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or FormatException or OverflowException)
        {
            return ValidationResult.Invalid(e.Message);
        }
    }

    public Strategy Create(StrategyDefinition definition) => new EthMakerStrategy(Settings(definition));

    private static MakerSettings Settings(StrategyDefinition definition)
    {
        if (definition.Name != Name || definition.Config is not null || definition.Payload.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException($"Expected '{Name}' and one payload containing all settings.");
        }

        MakerSettings settings = definition.Payload.Deserialize<MakerSettings>(BytexJson.Strict)
            ?? throw new JsonException("Missing maker settings.");
        if (settings.StrategyId is null || settings.OmsType != OmsType.Netting ||
            settings.Binance != CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider") ||
            settings.Okx != CandleSeries.Parse("bx-candle:v2/OKX/ETH-USDT/hour/4/last/provider"))
        {
            throw new ArgumentException("Use a netting strategy ID and the two 4h ETH spot provider series.");
        }

        if (settings.Lookback is < 12 or > 504 || settings.EntryScore is < 1m or > 8m ||
            settings.MinGapBps is <= 0m or > 50m || settings.MaxAgeBars is < 1 or > 42 ||
            settings.ReduceOnlyFrom.Value <= 0 || settings.ReduceOnlyFrom.Value % (4 * UnixNanos.NanosPerHour) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(definition), "Check lookback, spread cutoffs and inventory deadlines.");
        }

        if (settings.QuoteNotional is < 10m or > 10_000m || settings.InventoryLimit > 25_000m ||
            settings.InventoryLimit < settings.QuoteNotional)
        {
            throw new ArgumentOutOfRangeException(nameof(definition), "Check the quote amount and venue inventory limit.");
        }

        return settings;
    }
}
