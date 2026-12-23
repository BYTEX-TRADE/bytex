using System.Text.Json;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.Gate;

public sealed class GateAdaptiveMakerPlugin : IPlugin, IStrategyProvider, IRuntimeModuleProvider, IOrderScheduleProvider
{
    public string Id => "slx202.gate";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        registry.AddStrategyProvider(this);
        registry.AddRuntimeModuleProvider(this);
        registry.AddOrderScheduleProvider(this);
    }

    IReadOnlyList<StrategyDescriptor> IStrategyProvider.Describe() =>
        [new(nameof(GateAdaptiveMakerStrategy), "Gate opening range rejection", "Fade a failed break of the UTC opening range.", null)];

    IReadOnlyList<StrategyDescriptor> IRuntimeModuleProvider.Describe() => ScheduleDescription();

    IReadOnlyList<StrategyDescriptor> IOrderScheduleProvider.Describe() => ScheduleDescription();

    private static StrategyDescriptor[] ScheduleDescription() =>
        [new(nameof(AdaptiveMakerSchedule), "Adaptive maker", "Work post-only slices, then cross the remainder.", null)];

    public ValidationResult Validate(StrategyDefinition definition) => ValidateFactory(() => Create(definition));

    public ValidationResult Validate(RuntimeModuleDefinition definition) => ValidateFactory(() => Create(definition));

    public ValidationResult Validate(OrderScheduleDefinition definition) => ValidateFactory(() => Create(definition));

    public Strategy Create(StrategyDefinition definition) =>
        new GateAdaptiveMakerStrategy(Read<GateAdaptiveMakerConfig>(definition.Name, nameof(GateAdaptiveMakerStrategy), definition.Payload));

    public RuntimeModule Create(RuntimeModuleDefinition definition) => Schedule(definition.Name, definition.Payload);

    public OrderSchedule Create(OrderScheduleDefinition definition) => Schedule(definition.Name, definition.Payload);

    private static AdaptiveMakerSchedule Schedule(string name, JsonElement payload) =>
        new(Read<AdaptiveMakerScheduleConfig>(name, nameof(AdaptiveMakerSchedule), payload));

    private static T Read<T>(string name, string expected, JsonElement payload) where T : class
    {
        if (name != expected)
        {
            throw new ArgumentException($"Expected {expected}, received {name}.");
        }

        return payload.Deserialize<T>(BytexJson.Strict) ?? throw new JsonException($"Missing {expected} payload.");
    }

    private static ValidationResult ValidateFactory(Func<RuntimeModule> factory)
    {
        try
        {
            factory().Dispose();
            return ValidationResult.Valid;
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            return ValidationResult.Invalid(e.Message);
        }
    }
}
