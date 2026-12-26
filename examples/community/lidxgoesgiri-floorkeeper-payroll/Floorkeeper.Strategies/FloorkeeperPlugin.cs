using Bytex.Backtest;
using Bytex.Core.Plugins;
using Floorkeeper.Strategies.Venue;

namespace Floorkeeper.Strategies;

/// <summary>Tells the Engine about the monthly charge. The strategies need no registration: a run names their type.</summary>
public sealed class FloorkeeperPlugin : IPlugin, ISimulationModuleFactory
{
    public string Id => "floorkeeper";

    public string Version => "1.0.0";

    public IReadOnlyList<string> Names => [MonthlyCharge.ModuleName];

    public void Register(IPluginRegistry registry)
    {
    }

    public ISimulationModule Create(string name, IReadOnlyDictionary<string, string> parameters) => new MonthlyCharge(parameters);
}
