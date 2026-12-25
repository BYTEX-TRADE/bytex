using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.PerpBasisRegime;

public sealed class BasisPlugin : IPlugin, IStrategyProvider
{
    private const string StrategyName = "Perpetual Basis Volatility Regime Switch";

    public string Id => "slx202.basis-regime";

    public string Version => "1.0.1";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(StrategyName, StrategyName, "Trade ETH perpetuals from paired spot and perpetual closes.", null)];

    public ValidationResult Validate(StrategyDefinition definition)
    {
        try
        {
            _ = Parse(definition);
            return ValidationResult.Valid;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or FormatException or OverflowException)
        {
            return ValidationResult.Invalid(e.Message);
        }
    }

    public Strategy Create(StrategyDefinition definition) => new BasisStrategy(Parse(definition));

    private static BasisSettings Parse(StrategyDefinition definition)
    {
        if (definition.Name != StrategyName || definition.Config is not null || definition.Payload.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException($"Use '{StrategyName}' with a single payload containing the strategy settings.");
        }

        BasisSettings p = definition.Payload.Deserialize<BasisSettings>(BytexJson.Strict)
            ?? throw new JsonException("Expected a basis configuration.");

        if (p.StrategyId is null || p.OmsType != OmsType.Netting)
        {
            throw new ArgumentException("Supply a strategyId and use netting.");
        }

        if (p.Spot != CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider") ||
            p.Perpetual != CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/1/last/provider"))
        {
            throw new ArgumentException("Expected the hourly Binance ETHUSDT spot and USD-M ETHUSDT-PERP provider series.");
        }

        if (p.EntryZ is < 1m or > 6m || p.MinGapBps is <= 0m or > 100m || p.ExpansionRatio is <= 1m or > 3m)
        {
            throw new ArgumentOutOfRangeException(nameof(definition), "Check the dislocation and volatility thresholds.");
        }

        if (p.RiskFraction is <= 0m or > 0.01m || p.MaxNotional is <= 0m or > 100_000m ||
            p.FadeHours is < 1 or > 72 || p.TrendHours is < 1 or > 72 || p.CooldownHours is < 1 or > 48)
        {
            throw new ArgumentOutOfRangeException(nameof(definition), "Check the risk limits and holding periods.");
        }

        return p;
    }
}

internal sealed record BasisSettings : StrategyConfig
{
    public required CandleSeries Spot { get; init; }
    public required CandleSeries Perpetual { get; init; }
    public required decimal EntryZ { get; init; }
    public required decimal MinGapBps { get; init; }
    public required decimal ExpansionRatio { get; init; }
    public required decimal RiskFraction { get; init; }
    public required decimal MaxNotional { get; init; }
    public required int FadeHours { get; init; }
    public required int TrendHours { get; init; }
    public required int CooldownHours { get; init; }
}
