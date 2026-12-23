// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Plugins;

namespace Slx202.MultiAssetVolParity;

public sealed class MultiAssetVolParityPlugin : IPlugin
{
    public string Id => "slx202.multi-asset-vol-parity";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        // bytex.importable resolves the strategy from the loaded assembly.
    }
}
