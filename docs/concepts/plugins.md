# Plugins

A plugin is an assembly with one public `IPlugin` implementation. It registers
what it contributes:

```csharp
public sealed class MyPlugin : IPlugin
{
    public string Id => "acme.strategies";
    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        registry.AddStrategyProvider(new RuleGraphStrategyProvider());
        registry.AddDataClientFactory(new AcmeDataClientFactory());
        registry.AddIndicatorFactory(new AcmeIndicatorFactory());
    }
}
```

## Strategy providers

A provider turns an opaque definition into a `Strategy`:

```csharp
public interface IStrategyProvider
{
    string Id { get; }
    IReadOnlyList<StrategyDescriptor> Describe();
    ValidationResult Validate(StrategyDefinition definition);
    Strategy Create(StrategyDefinition definition);
}

public sealed record StrategyDefinition(string ProviderId, string Name, JsonElement Payload, StrategyConfig? Config = null);
```

The engine never looks inside `Payload`. The built-in provider
`bytex.importable` treats `Name` as a type name and `Payload` as the
strategy's config; anything else — rule graphs, scripts, parameter sets — is
a provider's own business. RuntimeModules and execution algorithms have matching
provider interfaces.

## Node types

A plugin may also implement `INodeTypeProvider`, which adds node types a
strategy document can use. It is not a registration: the host composes one
catalog from every provider it loaded, because a type id has to name exactly one
of them. The CLI does this for `--plugins` automatically, and
`examples/Bytex.Examples.Nodes` is the worked example. See
[documents](documents.md#node-types-from-a-plugin) for the prefix rules and the
`requires` block a document carries.

## Discovery

- **Dependency injection:** `services.AddBytex().AddPlugin<MyPlugin>()`, then
  `provider.BuildPluginRegistry()`.
- **Directory loading:** `PluginLoader.LoadFromDirectory("plugins")` loads
  each subdirectory (or top-level assembly) in an isolated
  `AssemblyLoadContext` that shares only `Bytex.*`, `Microsoft.Extensions.*`,
  and `System.*` with the host, so plugins can carry conflicting dependency
  versions. The CLI's `--plugins` option and `TradingNodeConfig.PluginDirectory`
  use this. A copy of a plugin the host already registered is left out, so a
  plugin's build output directory can be used as it is.
- **Manual:** `registry.AddPlugin(new MyPlugin())`.

Strategies referenced by type name only need their assembly loaded; a plugin
with an empty `Register` is enough to make an assembly discoverable (the
examples project does this).

## Adapters as plugins

Venue integrations register `IDataClientFactory` and
`IExecutionClientFactory` implementations keyed by name (`"BINANCE"`,
`"BYBIT"`, `"TARDIS"`, `"SANDBOX"`). Node configurations refer to the factory
name and supply the factory's config type as JSON.

## Compatibility

`IPlugin`, `IPluginRegistry`, the provider interfaces, and the definition
records are additive-only within a major version. A plugin built against
`Bytex.Core` 0.x loads on any later 0.x.
