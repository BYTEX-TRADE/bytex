using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Bytex.Core.Tests.Plugins;

// docs/design/0006-plugin-contract.md: the importable provider's name is an assembly-qualified type name, such as
// "MyStrategies.EmaCross, MyStrategies", including for a type that was loaded from the plugin folder.
public sealed class ImportablePluginTypeTests
{
    [Theory]
    [InlineData("{0}.EmaCross, {0}")]
    [InlineData("{0}.EmaCross, {0}, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null")]
    [InlineData("{0}.EmaCross")]
    public void A_strategy_loaded_from_a_plugin_assembly_is_created_from_its_name(string nameFormat)
    {
        string assemblyName = LoadPlugin();
        StrategyDefinition definition = Definition(nameFormat, assemblyName);
        var provider = new ImportableStrategyProvider();

        ValidationResult validation = provider.Validate(definition);

        Assert.True(validation.IsValid, string.Join("; ", validation.Errors));
        Assert.Equal(assemblyName, provider.Create(definition).GetType().Assembly.GetName().Name);
    }

    [Theory]
    [InlineData("{0}.EmaCross, {0}, Version=2.0.0.0")]
    [InlineData("{0}.EmaCross, {0}, PublicKeyToken=b03f5f7f11d50a3a")]
    public void A_name_asking_for_another_build_of_the_plugin_is_refused(string nameFormat)
    {
        StrategyDefinition definition = Definition(nameFormat, LoadPlugin());

        Assert.False(new ImportableStrategyProvider().Validate(definition).IsValid);
    }

    private static StrategyDefinition Definition(string nameFormat, string assemblyName) => new(ImportableStrategyProvider.ProviderId,
        string.Format(System.Globalization.CultureInfo.InvariantCulture, nameFormat, assemblyName),
        JsonDocument.Parse("{}").RootElement.Clone());

    private static string LoadPlugin()
    {
        string assemblyName = "MyStrategies" + Guid.NewGuid().ToString("N");
        PluginLoader.LoadFromAssembly(BuildPlugin(assemblyName));
        return assemblyName;
    }

    /// <summary>Writes a dll holding <c>{assemblyName}.EmaCross : Strategy</c>, which no load context knows about yet.</summary>
    private static string BuildPlugin(string assemblyName)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(assemblyName) { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        TypeBuilder type = assembly.DefineDynamicModule(assemblyName)
            .DefineType(assemblyName + ".EmaCross", TypeAttributes.Public | TypeAttributes.Class, typeof(Strategy));
        ILGenerator il = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, Type.EmptyTypes).GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Call, typeof(Strategy).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, [typeof(StrategyConfig)])!);
        il.Emit(OpCodes.Ret);
        type.CreateType();

        string path = Path.Combine(Directory.CreateTempSubdirectory("bytex-plugin-").FullName, assemblyName + ".dll");
        assembly.Save(path);
        return path;
    }
}
