using System.Reflection;
using System.Text.Json;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Bytex.Core.Tests.Plugins;

public sealed class BatchTwoRegistryTests
{
    private abstract class AbstractStrategy : Strategy { }
    private sealed class GenericStrategy<T> : Strategy { }
    public sealed class PlainStrategy : Strategy { }

    private static StrategyDefinition Definition(Type type, StrategyConfig? config = null) =>
        new(ImportableStrategyProvider.ProviderId, type.AssemblyQualifiedName!, default, config);

    [Fact]
    public void Issue4264_OnlyClosedConcreteStrategiesPassImportValidation()
    {
        var provider = new ImportableStrategyProvider();
        Assert.False(provider.Validate(Definition(typeof(AbstractStrategy))).IsValid);
        Assert.False(provider.Validate(Definition(typeof(GenericStrategy<>))).IsValid);
        Assert.True(provider.Validate(Definition(typeof(PlainStrategy))).IsValid);
        Assert.IsType<PlainStrategy>(provider.Create(Definition(typeof(PlainStrategy))));
    }

    [Fact]
    public void Issue4343_ParameterlessStrategyExplicitlyRejectsANondefaultOverlay()
    {
        var provider = new ImportableStrategyProvider();
        var configured = Definition(typeof(PlainStrategy), new StrategyConfig { StrategyId = new StrategyId("Configured-001") });
        Assert.Throws<JsonException>(() => provider.Create(configured));
        Assert.IsType<PlainStrategy>(provider.Create(Definition(typeof(PlainStrategy))));
    }

    private sealed class PartialAssembly : Assembly
    {
        public override string FullName => "LocalFixture";
        public override Type[] GetTypes() => throw new ReflectionTypeLoadException(
            [typeof(SamplePlugin), null], [new TypeLoadException("Unavailable local fixture type")]);
    }

    [Fact]
    public void Issue4396_PartialAssemblyStillDiscoversItsAvailableProvider()
    {
        Assert.IsType<SamplePlugin>(Assert.Single(PluginLoader.FindPlugins(new PartialAssembly())));
    }

    private sealed class TransactionPlugin(bool fail) : IPlugin
    {
        public string Id => "transaction";
        public string Version => "1";
        public void Register(IPluginRegistry registry)
        {
            registry.AddStrategyProvider(new ImportableStrategyProvider());
            new SamplePlugin().Register(registry);
            if (fail) { throw new InvalidOperationException("fixture registration failed"); }
        }
    }

    [Fact]
    public void Issue5137_FailedRegistrationRestoresPreviousAndAbsentProviders()
    {
        var registry = new PluginRegistry();
        var original = registry.StrategyProviders[ImportableStrategyProvider.ProviderId];
        Assert.Throws<InvalidOperationException>(() => registry.AddPlugin(new TransactionPlugin(true)));
        Assert.Same(original, registry.StrategyProviders[ImportableStrategyProvider.ProviderId]);
        Assert.False(registry.StrategyProviders.ContainsKey("sample.strategies"));
        Assert.Empty(registry.Plugins);
        var retry = new TransactionPlugin(false);
        registry.AddPlugin(retry);
        Assert.Same(retry, Assert.Single(registry.Plugins));
        Assert.True(registry.StrategyProviders.ContainsKey("sample.strategies"));
    }
}
