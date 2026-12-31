using System.Globalization;
using System.Text;
using System.Text.Json;
using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
namespace Bytex.Adapters.Tests.Bybit;

public sealed partial class BybitDataClientTests
{
    [Fact]
    public async Task Issue4086_Reopening_restores_quotes_and_trades()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Quotes(_perp), CancellationToken.None);
        await rig.Client.SubscribeAsync(Commands.Trades(_perp), CancellationToken.None);
        await rig.NextControlMessageAsync();
        await rig.NextControlMessageAsync();

        await rig.Client.DisconnectAsync(CancellationToken.None);
        await rig.Client.ConnectAsync(CancellationToken.None);
        WsSession reopened = await rig.Server.NextSessionAsync();
        Assert.Equal("subscribe orderbook.1.BTCUSDT,publicTrade.BTCUSDT", await rig.NextControlMessageAsync(reopened));
        await reopened.SendTextAsync(BybitPayloads.TopOfBookSnapshot);
        await reopened.SendTextAsync(BybitPayloads.PublicTrades);
        Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
        Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync());
    }
}
