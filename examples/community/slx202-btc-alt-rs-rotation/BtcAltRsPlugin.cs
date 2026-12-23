// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Plugins;

namespace Slx202.BtcAltRsRotation;

public sealed class BtcAltRsPlugin : IPlugin
{
    public string Id => "slx202.btc-alt-rs-rotation";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        // Loading this assembly makes the strategy type visible to bytex.importable.
    }
}
