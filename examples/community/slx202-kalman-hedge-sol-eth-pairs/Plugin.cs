using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.Kalman;

internal sealed record Settings : StrategyConfig
{
    public required CandleSeries[] Series { get; init; }
    public required long FlattenAt { get; init; }
    public required decimal Capital { get; init; }
    public required int Warmup { get; init; }
    public required decimal AlphaNoise { get; init; }
    public required decimal BetaNoise { get; init; }
    public required decimal MeasurementNoise { get; init; }
    public required decimal EntryZ { get; init; }
    public required decimal ExitZ { get; init; }
    public required decimal StopZ { get; init; }
    public required decimal VarianceLimit { get; init; }
    public required int MaxBars { get; init; }

    public void Check()
    {
        CandleSeries[] expected =
        [
            CandleSeries.Parse("bx-candle:v2/BINANCE/SOLUSDT/hour/4/last/provider"),
            CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider"),
        ];
        if (StrategyId is null || OmsType != OmsType.Netting || Series is null || !Series.SequenceEqual(expected))
        {
            throw new ArgumentException("Supply a strategy ID, netting OMS and the ordered feeds from backtest.json.");
        }

        if (FlattenAt <= 0 || FlattenAt % SynchronizedBars.Step != 0 || Capital is < 100m or > 100_000m ||
            Warmup is < 30 or > 10_000 || MaxBars is < 1 or > 1_000)
        {
            throw new ArgumentException("Check the four-hour cutoff, capital, warmup and holding period.");
        }

        if (AlphaNoise is < 0.00000001m or > 1m || BetaNoise is < 0.00000001m or > 1m ||
            MeasurementNoise is < 0.00000001m or > 1m || ExitZ < 0 || ExitZ >= EntryZ ||
            EntryZ >= StopZ || StopZ > 20 || VarianceLimit is <= 1 or > 100)
        {
            throw new ArgumentException("Use positive variances and 0 <= exit < entry < stop.");
        }
    }
}

public sealed class Plugin : IPlugin, IStrategyProvider
{
    public string Id => "slx202.kalman-sol-eth";
    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(Id, "Kalman SOL/ETH Relative-Value Pairs", "Tilt a funded SOL/ETH basket against standardized forecast errors.", null)];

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

    public Strategy Create(StrategyDefinition definition) => new KalmanStrategy(Read(definition));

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
