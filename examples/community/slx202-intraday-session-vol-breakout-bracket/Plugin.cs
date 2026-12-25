using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.SessionVol;

internal sealed record Settings : StrategyConfig
{
    public required CandleSeries[] Series { get; init; }
    public required decimal RiskUsdt { get; init; }
    public required decimal CapUsdt { get; init; }
    public required decimal Compression { get; init; }
    public required decimal Reward { get; init; }
    public required bool Trail { get; init; }

    public void Check()
    {
        CandleSeries[] expected =
        [
            CandleSeries.Parse("bx-candle:v2/BINANCE/AVAXUSDT/hour/1/last/provider"),
            CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider"),
        ];
        if (StrategyId is null || OmsType != OmsType.Netting || Series is null || !Series.SequenceEqual(expected))
        {
            throw new ArgumentException("Supply a strategy ID, netting OMS and the ordered feeds from backtest.json.");
        }

        if (RiskUsdt is <= 0 or > 1_000m || CapUsdt is < 100 or > 40_000m || RiskUsdt >= CapUsdt ||
            Compression is <= 0 or > 3m || Reward is < 1m or > 5m)
        {
            throw new ArgumentException("Check per-trade risk, cash ceiling, compression and reward multiple.");
        }

        if (ManageGtdExpiry || ManageContingentOrders)
        {
            throw new ArgumentException("The replay venue owns both GTD expiry and linked orders.");
        }
    }
}

public sealed class Plugin : IPlugin, IStrategyProvider
{
    public string Id => "slx202.session-vol-bracket";
    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry) => registry.AddStrategyProvider(this);

    public IReadOnlyList<StrategyDescriptor> Describe() =>
        [new(Id, "Intraday Session Volatility Bracket", "Trade a compressed session through a native GTD bracket with a close-based stop ratchet.", null)];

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

    public Strategy Create(StrategyDefinition definition) => new SessionVolStrategy(Read(definition));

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
