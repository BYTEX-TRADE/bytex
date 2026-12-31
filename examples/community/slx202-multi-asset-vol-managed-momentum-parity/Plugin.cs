using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.VolMomentum;

internal sealed record Settings : StrategyConfig
{
    public required CandleSeries[] Series { get; init; }
    public required long FlattenAt { get; init; }
    public required decimal UpdateRate { get; init; }
    public required decimal AnnualScale { get; init; }
    public required decimal Buffer { get; init; }
    public required bool Throttle { get; init; }
    public required decimal DrawdownStart { get; init; }
    public required decimal DrawdownEnd { get; init; }

    public void Check()
    {
        CandleSeries[] expected =
        [
            CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider"),
            CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider"),
            CandleSeries.Parse("bx-candle:v2/BINANCE/SOLUSDT/hour/4/last/provider"),
            CandleSeries.Parse("bx-candle:v2/BINANCE/LINKUSDT/hour/4/last/provider"),
        ];
        if (StrategyId is null || OmsType != OmsType.Netting || Series is null || !Series.SequenceEqual(expected))
        {
            throw new ArgumentException("Supply a strategy ID, netting OMS and the ordered feeds from backtest.json.");
        }

        if (FlattenAt <= 0 || FlattenAt % SynchronizedBars.Step != 0 ||
            UpdateRate is <= 0 or >= 1 || AnnualScale is <= 0 or > 1 || Buffer is < 0 or > 0.1m)
        {
            throw new ArgumentException("Check the reduction time, EW gain, annual risk scale and trading band.");
        }

        if (DrawdownStart <= 0 || DrawdownEnd <= DrawdownStart || DrawdownEnd >= 1m)
        {
            throw new ArgumentException("Drawdown thresholds must increase strictly between zero and one.");
        }
    }
}

public sealed class Plugin : IPlugin, IStrategyProvider
{
    public string Id => "slx202.vol-managed-momentum";
    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(Id, "Volatility-Managed Four-Asset Momentum", "Use inverse variance, joint risk and an equity brake on four trend sleeves.", null)];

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

    public Strategy Create(StrategyDefinition definition) => new VolMomentumStrategy(Read(definition));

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
