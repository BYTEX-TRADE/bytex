using Bytex.Core.Plugins;

namespace Xh1994.BookImbalanceMm;

/// <summary>
/// Exposes <see cref="BookImbalanceMmStrategy"/> to the Bytex plugin loader.
/// </summary>
public sealed class BookImbalanceMmPlugin : IPlugin
{
    public string Id => "xh1994.book-imbalance-mm";

    public string Version => typeof(BookImbalanceMmPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
