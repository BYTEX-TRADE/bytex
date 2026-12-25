using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.DeltaCarry;

internal sealed record Settings : StrategyConfig
{
    public required CandleSeries[] Series { get; init; }
    public required long FlattenAt { get; init; }
    public required decimal LegBudget { get; init; }
    public required decimal EntryZ { get; init; }
    public required decimal EntryRms { get; init; }
    public required decimal PanicRms { get; init; }
    public required decimal VolBudget { get; init; }
    public required decimal DeltaBand { get; init; }
    public required int MaxHours { get; init; }
    public required int SpotTicks { get; init; }
    public required int PerpTicks { get; init; }

    public void Check()
    {
        CandleSeries[] expected =
        [
            CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider"),
            CandleSeries.Parse("bx-candle:v2/BINANCEUSDM/ETHUSDT-PERP/hour/1/last/provider"),
        ];
        if (StrategyId is null || OmsType != OmsType.Netting || Series is null || !Series.SequenceEqual(expected))
        {
            throw new ArgumentException("Supply a strategy ID, netting OMS and the ordered feeds from backtest.json.");
        }

        if (FlattenAt <= 0 || FlattenAt % SynchronizedBars.Step != 0 || LegBudget is < 100m or > 40_000m ||
            MaxHours is < 1 or > 72 || SpotTicks is < 1 or > 500 || PerpTicks is < 1 or > 500)
        {
            throw new ArgumentException("Check the UTC cutoff, per-leg capital, order distances and holding time.");
        }

        if (EntryZ is <= 0 or > 10 || VolBudget <= 0 || VolBudget > EntryRms || EntryRms >= PanicRms ||
            PanicRms > 0.25m || DeltaBand is < 0 or > 0.1m)
        {
            throw new ArgumentException("Require ordered positive RMS limits and a delta tolerance no larger than 10%.");
        }
    }
}

public sealed class Plugin : IPlugin, IStrategyProvider
{
    public string Id => "slx202.eth-delta-carry";
    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(Id, "ETH Spot and Perpetual Delta Carry", "Pair spot ETH with a short linear perpetual above a two-way execution hurdle.", null)];

    public ValidationResult Validate(StrategyDefinition definition)
    {
        try
        {
            Read(definition);
            return ValidationResult.Valid;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or FormatException or OverflowException)
        {
            return ValidationResult.Invalid(e.Message);
        }
    }

    public Strategy Create(StrategyDefinition definition) => new DeltaCarryStrategy(Read(definition));

    private static Settings Read(StrategyDefinition definition)
    {
        JsonElement payload = definition.Payload;
        if (payload.ValueKind != JsonValueKind.Object ||
            payload.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != payload.GetPropertyCount())
        {
            throw new ArgumentException("Expected one settings object with unique property names.");
        }

        Settings settings = payload.Deserialize<Settings>(BytexJson.Strict) ?? throw new JsonException("Missing settings.");
        settings.Check();
        return settings;
    }
}
