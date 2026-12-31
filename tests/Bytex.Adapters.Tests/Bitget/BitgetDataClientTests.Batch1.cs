using System.Text.Json;
using Bytex.Adapters.Bitget;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
namespace Bytex.Adapters.Tests.Bitget;

public sealed partial class BitgetDataClientTests
{
    [Fact]
    public async Task Issue4088_Reopened_futures_client_receives_its_ticker()
    {
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Mark(_perp), CancellationToken.None);
        string original = await rig.NextControlMessageAsync();

        await rig.Client.DisconnectAsync(CancellationToken.None);
        await rig.Client.ConnectAsync(CancellationToken.None);
        WsSession reopened = await rig.Server.NextSessionAsync();
        Assert.Equal(original, await rig.NextControlMessageAsync(reopened));
        await reopened.SendTextAsync(BitgetPayloads.FuturesTicker);
        Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
    }
}
