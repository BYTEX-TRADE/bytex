using System.Text.Json;
using Bytex.Adapters.Okx;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Okx;

public sealed partial class OkxExecutionClientTests
{
    [Fact]
    public async Task Issue4679_BatchTwo_SpotWaitsForSuccessfulLoginAndSkipsPositions()
    {
        await using var rig = new Rig();
        await rig.ConnectAsync();
        await rig.Session.ReceiveTextAsync();
        await rig.Session.SendTextAsync("""{"event":"login","code":"60005","msg":"declined"}""");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Session.ReceiveTextAsync(TimeSpan.FromMilliseconds(350)));
        await rig.Session.SendTextAsync(OkxPayloads.LoginAck);
        using var orders = JsonDocument.Parse(await rig.Session.ReceiveTextAsync());
        using var account = JsonDocument.Parse(await rig.Session.ReceiveTextAsync());
        Assert.Equal("orders", orders.RootElement.GetProperty("args")[0].GetProperty("channel").GetString());
        Assert.Equal("account", account.RootElement.GetProperty("args")[0].GetProperty("channel").GetString());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Session.ReceiveTextAsync(TimeSpan.FromMilliseconds(350)));
    }
}
