using System.Text.Json;
using Bytex.Adapters.Okx;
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
using Bytex.Core.Adapters;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Okx;

public sealed partial class OkxRecordedTests
{
    [Fact]
    public async Task A_leverage_request_that_times_out_does_not_abort_the_connect()
    {
        using Fixture f = new(OkxInstrumentType.Swap, 3m);
        await f.Client.Instruments.LoadAllAsync(default);
        f.Reply = _ => throw new TaskCanceledException("synthetic transport timeout");
        await OfflineVenue.Delegate<Func<CancellationToken, Task>>(f.Client, "ApplyLeverageAsync")(CancellationToken.None);
        foreach (Instrument instrument in f.Client.Instruments.GetAll())
        {
            Assert.Contains(f.Calls, call => call.Body.Contains(instrument.RawSymbol.Value, StringComparison.Ordinal));
        }
    }
}
