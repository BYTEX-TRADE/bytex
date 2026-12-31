using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Bytex.Core.Adapters;
using Bytex.Core.Indicators;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;
using Microsoft.Extensions.DependencyInjection;

namespace Bytex.Core.Plugins;

public sealed record ValidationResult(bool IsValid, IReadOnlyList<string> Errors)
{
    public static readonly ValidationResult Valid = new(true, []);

    public static ValidationResult Invalid(params string[] errors) => new(false, errors);
}

/// <summary>
/// A definition the engine can turn into a strategy through a provider. The payload is opaque to the engine.
/// </summary>
public sealed record StrategyDefinition(string ProviderId, string Name, JsonElement Payload, StrategyConfig? Config = null);

public sealed record RuntimeModuleDefinition(string ProviderId, string Name, JsonElement Payload, RuntimeModuleConfig? Config = null);

public sealed record OrderScheduleDefinition(string ProviderId, string Name, JsonElement Payload, OrderScheduleConfig? Config = null);

public sealed record StrategyDescriptor(string Name, string DisplayName, string? Description, JsonElement? ParameterSchema);

public interface IStrategyProvider
{
    string Id { get; }

    IReadOnlyList<StrategyDescriptor> Describe();

    ValidationResult Validate(StrategyDefinition definition);

    Strategy Create(StrategyDefinition definition);
}

public interface IRuntimeModuleProvider
{
    string Id { get; }

    IReadOnlyList<StrategyDescriptor> Describe();

    ValidationResult Validate(RuntimeModuleDefinition definition);

    RuntimeModule Create(RuntimeModuleDefinition definition);
}

public interface IOrderScheduleProvider
{
    string Id { get; }

    IReadOnlyList<StrategyDescriptor> Describe();

    ValidationResult Validate(OrderScheduleDefinition definition);

    OrderSchedule Create(OrderScheduleDefinition definition);
}

public interface IPluginRegistry
{
    void AddStrategyProvider(IStrategyProvider provider);

    void AddRuntimeModuleProvider(IRuntimeModuleProvider provider);

    void AddOrderScheduleProvider(IOrderScheduleProvider provider);

    void AddDataClientFactory(IDataClientFactory factory);

    void AddExecutionClientFactory(IExecutionClientFactory factory);

    void AddIndicatorFactory(IIndicatorFactory factory);
}

/// <summary>
/// Entry point of a plugin assembly.
/// </summary>
public interface IPlugin
{
    string Id { get; }

    string Version { get; }

    void Register(IPluginRegistry registry);
}

/// <summary>
/// Holds everything plugins contribute and resolves providers and factories by id.
/// </summary>
public sealed class PluginRegistry : IPluginRegistry
{
    private readonly Dictionary<string, IStrategyProvider> _strategyProviders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IRuntimeModuleProvider> _runtimeModuleProviders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IOrderScheduleProvider> _orderScheduleProviders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IDataClientFactory> _dataClientFactories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IExecutionClientFactory> _executionClientFactories = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<IIndicatorFactory> _indicatorFactories = new();
    private readonly List<IPlugin> _plugins = new();

    public PluginRegistry() : this(includeDefaults: true) { }

    private PluginRegistry(bool includeDefaults)
    {
        if (includeDefaults)
        {
            AddStrategyProvider(new ImportableStrategyProvider());
            AddRuntimeModuleProvider(new ImportableRuntimeModuleProvider());
        }
    }

    public IReadOnlyList<IPlugin> Plugins => _plugins;

    public IReadOnlyDictionary<string, IStrategyProvider> StrategyProviders => _strategyProviders;

    public IReadOnlyDictionary<string, IRuntimeModuleProvider> RuntimeModuleProviders => _runtimeModuleProviders;

    public IReadOnlyDictionary<string, IOrderScheduleProvider> OrderScheduleProviders => _orderScheduleProviders;

    public IReadOnlyDictionary<string, IDataClientFactory> DataClientFactories => _dataClientFactories;

    public IReadOnlyDictionary<string, IExecutionClientFactory> ExecutionClientFactories => _executionClientFactories;

    public IReadOnlyList<IIndicatorFactory> IndicatorFactories => _indicatorFactories;

    public void AddPlugin(IPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        lock (_plugins)
        {
            if (_plugins.Any(p => p.Id == plugin.Id))
            {
                throw new InvalidOperationException($"Plugin {plugin.Id} is already registered.");
            }

            var additions = new PluginRegistry(includeDefaults: false);
            plugin.Register(additions);
            Merge(_strategyProviders, additions._strategyProviders);
            Merge(_runtimeModuleProviders, additions._runtimeModuleProviders);
            Merge(_orderScheduleProviders, additions._orderScheduleProviders);
            Merge(_dataClientFactories, additions._dataClientFactories);
            Merge(_executionClientFactories, additions._executionClientFactories);
            _indicatorFactories.AddRange(additions._indicatorFactories);
            _plugins.Add(plugin);
        }

        static void Merge<T>(Dictionary<string, T> target, Dictionary<string, T> entries)
        {
            foreach (var (key, value) in entries) { target[key] = value; }
        }
    }

    public void AddStrategyProvider(IStrategyProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _strategyProviders[provider.Id] = provider;
    }

    public void AddRuntimeModuleProvider(IRuntimeModuleProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _runtimeModuleProviders[provider.Id] = provider;
    }

    public void AddOrderScheduleProvider(IOrderScheduleProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _orderScheduleProviders[provider.Id] = provider;
    }

    public void AddDataClientFactory(IDataClientFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _dataClientFactories[factory.Name] = factory;
    }

    public void AddExecutionClientFactory(IExecutionClientFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _executionClientFactories[factory.Name] = factory;
    }

    public void AddIndicatorFactory(IIndicatorFactory factory) => _indicatorFactories.Add(factory ?? throw new ArgumentNullException(nameof(factory)));

    public Strategy CreateStrategy(StrategyDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!_strategyProviders.TryGetValue(definition.ProviderId, out IStrategyProvider? provider))
        {
            throw new InvalidOperationException($"No strategy provider registered with id '{definition.ProviderId}'.");
        }

        ValidationResult validation = provider.Validate(definition);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException($"Strategy definition '{definition.Name}' is invalid: {string.Join("; ", validation.Errors)}");
        }

        return provider.Create(definition);
    }

    public RuntimeModule CreateRuntimeModule(RuntimeModuleDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!_runtimeModuleProviders.TryGetValue(definition.ProviderId, out IRuntimeModuleProvider? provider))
        {
            throw new InvalidOperationException($"No runtimeModule provider registered with id '{definition.ProviderId}'.");
        }

        ValidationResult validation = provider.Validate(definition);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException($"RuntimeModule definition '{definition.Name}' is invalid: {string.Join("; ", validation.Errors)}");
        }

        return provider.Create(definition);
    }

    public OrderSchedule CreateOrderSchedule(OrderScheduleDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!_orderScheduleProviders.TryGetValue(definition.ProviderId, out IOrderScheduleProvider? provider))
        {
            throw new InvalidOperationException($"No execution algorithm provider registered with id '{definition.ProviderId}'.");
        }

        ValidationResult validation = provider.Validate(definition);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException($"OrderSchedule definition '{definition.Name}' is invalid: {string.Join("; ", validation.Errors)}");
        }

        return provider.Create(definition);
    }

    public IIndicator CreateIndicator(string name, IReadOnlyDictionary<string, string> parameters)
    {
        foreach (IIndicatorFactory factory in _indicatorFactories)
        {
            if (factory.Names.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                return factory.Create(name, parameters);
            }
        }

        throw new InvalidOperationException($"No indicator factory can create '{name}'.");
    }
}

/// <summary>
/// Built-in provider: <c>Name</c> is an assembly-qualified type name and the payload is the strategy's config.
/// </summary>
public sealed class ImportableStrategyProvider : IStrategyProvider
{
    public const string ProviderId = "bytex.importable";

    public string Id => ProviderId;

    public IReadOnlyList<StrategyDescriptor> Describe() => [new StrategyDescriptor("<type name>", "Importable strategy", "Any Strategy subclass referenced by assembly-qualified type name.", null)];

    public ValidationResult Validate(StrategyDefinition definition)
    {
        Type? type = ResolveType(definition.Name);
        if (type is null)
        {
            return ValidationResult.Invalid($"Type '{definition.Name}' could not be resolved.");
        }

        if (!typeof(Strategy).IsAssignableFrom(type))
        {
            return ValidationResult.Invalid($"Type '{definition.Name}' is not a Strategy.");
        }
        if (type.IsAbstract || type.ContainsGenericParameters)
        {
            return ValidationResult.Invalid($"Type '{definition.Name}' is not a concrete Strategy.");
        }

        return ValidationResult.Valid;
    }

    public Strategy Create(StrategyDefinition definition)
    {
        Type type = ResolveType(definition.Name) ?? throw new InvalidOperationException($"Type '{definition.Name}' could not be resolved.");
        if (!typeof(Strategy).IsAssignableFrom(type) || type.IsAbstract || type.ContainsGenericParameters)
        {
            throw new InvalidOperationException($"Type '{definition.Name}' is not a concrete Strategy.");
        }
        return (Strategy)TypeActivator.Create(type, definition.Payload, definition.Config);
    }

    internal static Type? ResolveType(string name)
    {
        // A plugin's types live in its own load context, which only a resolver over the loaded assemblies can see.
        Type? type = Type.GetType(name, throwOnError: false) ??
            Type.GetType(name, FindLoadedAssembly, typeResolver: null, throwOnError: false);
        if (type is not null)
        {
            return type;
        }

        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            type = assembly.GetType(name, throwOnError: false);
            if (type is not null)
            {
                return type;
            }

            type = PluginLoader.LoadableTypes(assembly).FirstOrDefault(t => t.FullName == name || t.Name == name);
            if (type is not null)
            {
                return type;
            }
        }

        return null;
    }

    // Match what the default binder accepts: a request for a newer version or another key is not this assembly.
    private static Assembly? FindLoadedAssembly(AssemblyName wanted) =>
        AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(assembly =>
        {
            AssemblyName loaded = assembly.GetName();
            return AssemblyName.ReferenceMatchesDefinition(wanted, loaded) &&
                (wanted.Version is null || loaded.Version >= wanted.Version) &&
                (wanted.GetPublicKeyToken() is not { Length: > 0 } token || token.AsSpan().SequenceEqual(loaded.GetPublicKeyToken()));
        });
}

public sealed class ImportableRuntimeModuleProvider : IRuntimeModuleProvider
{
    public string Id => ImportableStrategyProvider.ProviderId;

    public IReadOnlyList<StrategyDescriptor> Describe() => [new StrategyDescriptor("<type name>", "Importable runtimeModule", "Any RuntimeModule subclass referenced by assembly-qualified type name.", null)];

    public ValidationResult Validate(RuntimeModuleDefinition definition)
    {
        Type? type = ImportableStrategyProvider.ResolveType(definition.Name);
        if (type is null)
        {
            return ValidationResult.Invalid($"Type '{definition.Name}' could not be resolved.");
        }

        return typeof(RuntimeModule).IsAssignableFrom(type) && !type.IsAbstract && !type.ContainsGenericParameters
            ? ValidationResult.Valid
            : ValidationResult.Invalid($"Type '{definition.Name}' is not a concrete RuntimeModule.");
    }

    public RuntimeModule Create(RuntimeModuleDefinition definition)
    {
        Type type = ImportableStrategyProvider.ResolveType(definition.Name) ?? throw new InvalidOperationException($"Type '{definition.Name}' could not be resolved.");
        if (!typeof(RuntimeModule).IsAssignableFrom(type) || type.IsAbstract || type.ContainsGenericParameters)
        {
            throw new InvalidOperationException($"Type '{definition.Name}' is not a concrete RuntimeModule.");
        }

        return (RuntimeModule)TypeActivator.Create(type, definition.Payload, definition.Config);
    }
}

internal static class TypeActivator
{
    /// <summary>
    /// Creates an runtimeModule from a type: uses the single-parameter config constructor when available, deserialising the payload into it.
    /// </summary>
    public static object Create(Type type, JsonElement payload, RuntimeModuleConfig? baseConfig)
    {
        ConstructorInfo[] constructors = type.GetConstructors();
        ConstructorInfo? configCtor = constructors.FirstOrDefault(c => c.GetParameters().Length == 1 && typeof(RuntimeModuleConfig).IsAssignableFrom(c.GetParameters()[0].ParameterType));
        if (configCtor is not null)
        {
            Type configType = configCtor.GetParameters()[0].ParameterType;
            object config = payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                ? Activator.CreateInstance(configType) ?? throw new InvalidOperationException($"Cannot create {configType.Name}.")
                : JsonSerializer.Deserialize(payload.GetRawText(), configType, BytexJson.Strict) ?? throw new InvalidOperationException($"Cannot deserialise {configType.Name}.");

            if (baseConfig is not null)
            {
                MergeBaseConfig(config, baseConfig, payload);
            }

            return configCtor.Invoke([config]);
        }

        ConstructorInfo? defaultCtor = constructors.FirstOrDefault(c => c.GetParameters().Length == 0);
        if (defaultCtor is not null)
        {
            if (payload.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object))
            {
                throw new JsonException($"Configuration for {type.Name} must be an empty object or null.");
            }

            if (payload.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty member in payload.EnumerateObject())
                {
                    throw new JsonException($"Configuration member '{member.Name}' is unsupported by {type.Name}.");
                }
            }

            if (baseConfig is not null)
            {
                var defaults = Untouched(baseConfig.GetType());
                foreach (var property in baseConfig.GetType().GetProperties().Where(p => p.CanRead && p.GetIndexParameters().Length == 0))
                {
                    if (!IsDefault(property.GetValue(baseConfig), defaults is null ? null : property.GetValue(defaults)))
                    {
                        throw new JsonException($"Configuration member '{property.Name}' is unsupported by {type.Name}.");
                    }
                }
            }
            return defaultCtor.Invoke([]);
        }

        throw new InvalidOperationException($"Type {type.Name} has no usable constructor (expected (TConfig) or ()).");
    }

    /// <summary>A config of the same type with nothing set, to tell "the payload said so" from "this is the default".</summary>
    private static object? Untouched(Type configType)
    {
        try
        {
            return configType.GetConstructor(Type.EmptyTypes) is null ? null : Activator.CreateInstance(configType);
        }
        catch (Exception e) when (e is MissingMethodException or TargetInvocationException or MemberAccessException)
        {
            return null;
        }
    }

    /// <summary>True when the payload left this property alone: null, the type's own default, or an empty collection.</summary>
    private static bool IsDefault(object? current, object? untouched)
    {
        if (current is null)
        {
            return true;
        }

        if (current is IEnumerable items and not string)
        {
            return !items.GetEnumerator().MoveNext();
        }

        return untouched is not null && Equals(current, untouched);
    }

    private static void MergeBaseConfig(object config, RuntimeModuleConfig baseConfig, JsonElement payload)
    {
        // Explicit JSON (including false, null and empty arrays) wins. An
        // engine overlay contributes only settings changed from its own defaults.
        var supplied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (payload.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty member in payload.EnumerateObject())
            {
                supplied.Add(member.Name);
            }
        }

        var defaults = Untouched(baseConfig.GetType()) ??
            (baseConfig is StrategyConfig ? new StrategyConfig() : new RuntimeModuleConfig());
        foreach (PropertyInfo property in baseConfig.GetType().GetProperties())
        {
            PropertyInfo? target = config.GetType().GetProperty(property.Name);
            if (target is null || !target.CanWrite || !property.CanRead || property.GetIndexParameters().Length != 0)
            {
                continue;
            }

            string name = target.GetCustomAttribute<System.Text.Json.Serialization.JsonPropertyNameAttribute>()?.Name ?? target.Name;
            object? value = property.GetValue(baseConfig);
            if (!supplied.Contains(name) && value is not null &&
                !IsDefault(value, defaults.GetType().GetProperty(property.Name)?.GetValue(defaults)))
            {
                target.SetValue(config, value);
            }
        }
    }
}

/// <summary>
/// Loads plugin assemblies from a directory, each in its own isolated load context.
/// </summary>
public static class PluginLoader
{
    public static IReadOnlyList<IPlugin> LoadFromDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory))
        {
            return [];
        }

        List<IPlugin> plugins = new();
        foreach (string pluginDir in Directory.GetDirectories(directory))
        {
            foreach (string dll in Directory.GetFiles(pluginDir, "*.dll"))
            {
                plugins.AddRange(LoadFromAssembly(dll));
            }
        }

        foreach (string dll in Directory.GetFiles(directory, "*.dll"))
        {
            plugins.AddRange(LoadFromAssembly(dll));
        }

        return plugins;
    }

    public static IReadOnlyList<IPlugin> LoadFromAssembly(string assemblyPath)
    {
        PluginLoadContext context = new(assemblyPath);
        Assembly assembly = context.LoadFromAssemblyPath(Path.GetFullPath(assemblyPath));
        return FindPlugins(assembly);
    }

    internal static IEnumerable<Type> LoadableTypes(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException error)
        {
            foreach (Exception? failure in error.LoaderExceptions)
            {
                if (failure is not null) { System.Diagnostics.Trace.TraceWarning("Type unavailable in {0}: {1}", assembly.FullName, failure.Message); }
            }
            return error.Types.OfType<Type>();
        }
    }

    public static IReadOnlyList<IPlugin> FindPlugins(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        List<IPlugin> plugins = new();
        foreach (Type type in LoadableTypes(assembly))
        {
            if (typeof(IPlugin).IsAssignableFrom(type) && !type.IsAbstract && !type.ContainsGenericParameters && type.GetConstructor(Type.EmptyTypes) is not null)
            {
                plugins.Add((IPlugin)Activator.CreateInstance(type)!);
            }
        }

        return plugins;
    }

    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;

        public PluginLoadContext(string pluginPath)
            : base(isCollectible: false)
        {
            _resolver = new AssemblyDependencyResolver(pluginPath);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // Share the engine and its dependencies with the host.
            if (assemblyName.Name is { } name && (name.StartsWith("Bytex.", StringComparison.Ordinal) || name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal) || name.StartsWith("System.", StringComparison.Ordinal)))
            {
                return null;
            }

            string? path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path is null ? null : LoadFromAssemblyPath(path);
        }

        protected override nint LoadUnmanagedDll(string unmanagedDllName)
        {
            string? path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is null ? nint.Zero : LoadUnmanagedDllFromPath(path);
        }
    }
}

/// <summary>
/// Dependency-injection helpers for hosting the engine.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddBytex(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<PluginRegistry>();
        return services;
    }

    public static IServiceCollection AddPlugin<TPlugin>(this IServiceCollection services) where TPlugin : class, IPlugin, new()
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IPlugin, TPlugin>();
        return services;
    }

    public static PluginRegistry BuildPluginRegistry(this IServiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        PluginRegistry registry = provider.GetRequiredService<PluginRegistry>();
        foreach (IPlugin plugin in provider.GetServices<IPlugin>())
        {
            if (registry.Plugins.All(p => p.Id != plugin.Id))
            {
                registry.AddPlugin(plugin);
            }
        }

        return registry;
    }
}
