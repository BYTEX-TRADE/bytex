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
    [InlineData("MyStrategies.EmaCross, {0}")]
    [InlineData("MyStrategies.EmaCross, {0}, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null")]
    [InlineData("MyStrategies.EmaCross")]
    public void A_strategy_loaded_from_a_plugin_assembly_is_created_from_its_name(string nameFormat)
    {
        string assemblyName = "MyStrategies" + Guid.NewGuid().ToString("N");
        PluginLoader.LoadFromAssembly(BuildPlugin(assemblyName));
        var definition = new StrategyDefinition(ImportableStrategyProvider.ProviderId,
            string.Format(System.Globalization.CultureInfo.InvariantCulture, nameFormat, assemblyName),
            JsonDocument.Parse("{}").RootElement.Clone());
        var provider = new ImportableStrategyProvider();

        ValidationResult validation = provider.Validate(definition);

        Assert.True(validation.IsValid, string.Join("; ", validation.Errors));
        Assert.Equal(assemblyName, provider.Create(definition).GetType().Assembly.GetName().Name);
    }

    /// <summary>Writes a dll holding <c>MyStrategies.EmaCross : Strategy</c>, which no load context knows about yet.</summary>
    private static string BuildPlugin(string assemblyName)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(assemblyName) { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        TypeBuilder type = assembly.DefineDynamicModule(assemblyName)
            .DefineType("MyStrategies.EmaCross", TypeAttributes.Public | TypeAttributes.Class, typeof(Strategy));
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
