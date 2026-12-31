using Bytex.Core.Plugins;

namespace ExitPilot.Tests;

public sealed class SetupTests
{
    [Fact]
    public void Bytex_finds_the_plugin()
    {
        IPlugin plugin = Assert.Single(PluginLoader.FindPlugins(typeof(ExitPilotPlugin).Assembly));
        Assert.Equal("exitpilot", plugin.Id);
    }
}
