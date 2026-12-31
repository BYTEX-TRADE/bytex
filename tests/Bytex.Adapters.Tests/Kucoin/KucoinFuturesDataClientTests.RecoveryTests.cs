using System.Text.Json;
using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Kucoin;

public sealed partial class KucoinFuturesDataClientTests
{
    [Fact]
    public async Task Issue4465_Reopening_the_futures_client_restores_the_original_trade_feed()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Trades(_btc), CancellationToken.None);
        await rig.NextControlAsync();
        await rig.Client.DisconnectAsync(CancellationToken.None);
        await rig.Client.ConnectAsync(CancellationToken.None);

        var replacement = await rig.Server.NextSessionAsync();
        Assert.Contains("/contractMarket/execution:XBTUSDTM", await replacement.ReceiveTextAsync(), StringComparison.Ordinal);
        await replacement.SendTextAsync("""
            {"type":"message","topic":"/contractMarket/execution:XBTUSDTM","data":{"symbol":"XBTUSDTM","side":"buy","size":12,"price":"84117","tradeId":"417","ts":1729177117878000000}}
            """);
        Assert.Equal("417", Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync()).TradeId.Value);
    }
}
