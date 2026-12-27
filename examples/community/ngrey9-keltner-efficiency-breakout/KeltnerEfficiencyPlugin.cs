using System.Text.Json;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Ngrey9.KeltnerEfficiencyBreakout;

/// <summary>
/// Plugin entry point exposing <see cref="KeltnerEfficiencyBreakoutStrategy"/> via
/// <c>--plugins &lt;build-output-directory&gt;</c>.
/// </summary>
public sealed class KeltnerEfficiencyPlugin : IPlugin
{
    public const string PluginId = "ngrey9.keltner-efficiency-breakout";

    public string Id => PluginId;

    public string Version => typeof(KeltnerEfficiencyPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.AddStrategyProvider(new KeltnerEfficiencyStrategyProvider());
    }
}

public sealed class KeltnerEfficiencyStrategyProvider : IStrategyProvider
{
    public const string StrategyName = "keltner-efficiency-breakout";

    public string Id => KeltnerEfficiencyPlugin.PluginId;

    public IReadOnlyList<StrategyDescriptor> Describe() =>
    [
        new StrategyDescriptor(
            StrategyName,
            "Keltner Efficiency Regime Breakout",
            "Long-only Keltner channel breakout gated by exact-decimal Kaufman Efficiency Ratio and EMA trend slope with ATR sizing and trailing stop.",
            null),
    ];

    public ValidationResult Validate(StrategyDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!string.Equals(definition.Name, StrategyName, StringComparison.Ordinal))
        {
            return ValidationResult.Invalid($"Unknown strategy '{definition.Name}'. Expected '{StrategyName}'.");
        }

        if (!TryDeserializeConfig(definition.Payload, out KeltnerEfficiencyConfig? config, out string? error))
        {
            return ValidationResult.Invalid(error!);
        }

        IReadOnlyList<string> errors = config!.Validate();
        return errors.Count == 0 ? ValidationResult.Valid : ValidationResult.Invalid([.. errors]);
    }

    public Strategy Create(StrategyDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!TryDeserializeConfig(definition.Payload, out KeltnerEfficiencyConfig? config, out string? error))
        {
            throw new InvalidOperationException(error);
        }

        if (definition.Config is { StrategyId: { } id } && config!.StrategyId is null)
        {
            config = config with { StrategyId = id };
        }

        return new KeltnerEfficiencyBreakoutStrategy(config!);
    }

    private static bool TryDeserializeConfig(JsonElement payload, out KeltnerEfficiencyConfig? config, out string? error)
    {
        try
        {
            config = payload.Deserialize<KeltnerEfficiencyConfig>(BytexJson.Strict);
            if (config is null)
            {
                error = "Strategy payload deserialized to null.";
                return false;
            }

            error = null;
            return true;
        }
        catch (JsonException e)
        {
            config = null;
            error = $"Invalid strategy payload: {e.Message}";
            return false;
        }
    }
}
