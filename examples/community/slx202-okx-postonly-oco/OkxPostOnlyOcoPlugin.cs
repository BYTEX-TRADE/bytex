// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Plugins;

namespace Slx202;

public sealed class OkxPostOnlyOcoPlugin : IPlugin
{
    public string Id => "slx202.okx-postonly-oco";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        // The host resolves Slx202.OkxPostOnlyOco through bytex.importable.
    }
}
