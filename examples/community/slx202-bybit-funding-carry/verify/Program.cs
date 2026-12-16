// SPDX-License-Identifier: Apache-2.0
using System.Globalization;
using Slx202.BybitCarry.Verification;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args is ["fetch", var path])
{
    await BybitData.FetchAsync(path);
}
else if (args is ["check", var config, var first, var second])
{
    await Replay.CheckAsync(config, first, second);
}
else
{
    throw new ArgumentException("Use fetch <empty-catalog> or check <backtest.json> <first-result.json> <second-result.json>.");
}
