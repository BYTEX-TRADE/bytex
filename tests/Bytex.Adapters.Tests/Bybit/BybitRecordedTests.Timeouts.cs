using System.Text.Json;
using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Positions;
using Bytex.Core.Adapters;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Bybit;

public sealed partial class BybitRecordedTests
{
    [Fact]
    public async Task A_leverage_request_that_times_out_does_not_abort_the_connect()
    {
        using Fixture f = new(leverage: 3m);
        f.Reply = _ => throw new TaskCanceledException("synthetic transport timeout");
        await OfflineVenue.Delegate<Func<CancellationToken, Task>>(f.Exec, "ApplyLeverageAsync")(CancellationToken.None);
        Assert.NotEmpty(f.Calls);
    }
}
