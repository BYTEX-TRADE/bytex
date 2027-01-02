using System.Text.Json;
using Bytex.Adapters.Gate;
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
using Bytex.Core.Adapters;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Gate;

public sealed partial class GateRecordedExecutionTests
{
    [Fact]
    public async Task A_leverage_request_that_times_out_does_not_abort_the_connect()
    {
        using Fixture f = new(leverage: 3m);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        HashSet<string> asked = new(StringComparer.Ordinal);
        f.Reply = uri =>
        {
            asked.Add(uri.AbsolutePath);
            throw new TaskCanceledException("synthetic transport timeout");
        };
        await OfflineVenue.Delegate<Func<CancellationToken, Task>>(f.Client, "ApplyLeverageAsync")(CancellationToken.None);
        Assert.Equal(f.Instruments.GetAll().Count, asked.Count);
    }
}
