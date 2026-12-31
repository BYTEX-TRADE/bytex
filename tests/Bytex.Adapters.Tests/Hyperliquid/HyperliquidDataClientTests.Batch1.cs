using System.Text.Json;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
namespace Bytex.Adapters.Tests.Hyperliquid;

public sealed partial class HyperliquidDataClientTests
{
    [Fact]
    public async Task Issue4467_Original_trade_interest_survives_reopening_session()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Trades(rig.Btc), CancellationToken.None);
        await rig.Session.ReceiveTextAsync();

        await rig.Client.DisconnectAsync(CancellationToken.None);
        await rig.Client.ConnectAsync(CancellationToken.None);
        var reopened = await rig.Server.NextSessionAsync();
        Assert.Contains("trades", await reopened.ReceiveTextAsync(), StringComparison.Ordinal);
        await reopened.SendTextAsync(HyperliquidPayloads.TradesChannel);
        Assert.Equal(rig.Btc, Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync()).MarketKey);
    }
}
