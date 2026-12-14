using Bytex.Core.Plugins;

namespace Driftwork.Strategies;

/// <summary>
/// Exposes <see cref="KeltnerPullbackTrend"/> when loaded through <c>--plugins</c>.
/// </summary>
public sealed class KeltnerPullbackPlugin : IPlugin
{
    public string Id => "driftwork.keltner_pullback_trend";

    public string Version => typeof(KeltnerPullbackPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
