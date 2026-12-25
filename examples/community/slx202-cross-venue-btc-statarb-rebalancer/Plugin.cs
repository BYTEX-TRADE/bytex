using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.BtcArb;

internal sealed record Settings : StrategyConfig
{
    public required CandleSeries[] Series { get; init; }
    public required long ReduceFrom { get; init; }
    public required long FlattenAt { get; init; }
    public required decimal CenterBtc { get; init; }
    public required decimal ClipBtc { get; init; }
    public required decimal Rate { get; init; }
    public required decimal EntryZ { get; init; }
    public required decimal ReleaseZ { get; init; }
    public required int MaxQuoteBars { get; init; }
    public required bool UseSpread { get; init; }

    public void Check()
    {
        CandleSeries[] expected =
        [
            CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider"),
            CandleSeries.Parse("bx-candle:v2/OKX/BTC-USDT/hour/4/last/provider"),
        ];
        if (StrategyId is null || OmsType != OmsType.Netting || Series is null || !Series.SequenceEqual(expected))
        {
            throw new ArgumentException("Supply a strategy ID, netting OMS and the ordered feeds from backtest.json.");
        }

        if (ReduceFrom <= 0 || FlattenAt <= ReduceFrom || ReduceFrom % SynchronizedBars.Step != 0 ||
            FlattenAt % SynchronizedBars.Step != 0 || MaxQuoteBars is < 1 or > 12)
        {
            throw new ArgumentException("Check the four-hour reduction interval and maximum quote lifetime.");
        }

        if (ClipBtc is < 0.001m or > 0.1m || CenterBtc <= 2m * ClipBtc || CenterBtc > 0.25m ||
            ClipBtc % 0.00001m != 0 || CenterBtc % 0.00001m != 0 || Rate is <= 0 or >= 1 ||
            ReleaseZ < 0 || EntryZ <= ReleaseZ || EntryZ > 20)
        {
            throw new ArgumentException("Supply BTC lots, a funded center, an EW rate and ordered z thresholds.");
        }
    }
}

public sealed class Plugin : IPlugin, IStrategyProvider
{
    public string Id => "slx202.btc-dislocation";
    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(Id, "Cross-Venue BTC Inventory Rebalancer", "Target opposing BTC inventory changes on two pre-funded cash books.", null)];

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

    public Strategy Create(StrategyDefinition definition) => new BtcArbStrategy(Read(definition));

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
