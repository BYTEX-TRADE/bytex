using System.Text.Json;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Hyperliquid;

public sealed partial class HyperliquidExecutionClientTests
{
    [Fact]
    public async Task Issue4317_BatchTwo_MissingHyperliquidOrderKeepsRequester()
    {
        await using var rig = await new Rig().ConnectAsync();
        var missing = Pending(rig);
        await Amend(rig, missing);
        var refusal = Assert.IsType<OrderModifyRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Equal(missing.StrategyId, refusal.StrategyId);
    }
}
