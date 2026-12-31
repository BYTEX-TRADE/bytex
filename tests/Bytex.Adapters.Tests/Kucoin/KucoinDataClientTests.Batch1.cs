using System.Globalization;
using System.Text.Json;
using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
namespace Bytex.Adapters.Tests.Kucoin;

public sealed partial class KucoinDataClientTests
{
    [Fact]
    public async Task Issue4465_Original_trade_interest_survives_reopening_session()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Trades(_btc), CancellationToken.None);
        await rig.Session.ReceiveTextAsync();

        await rig.Client.DisconnectAsync(CancellationToken.None);
        await rig.Client.ConnectAsync(CancellationToken.None);
        var reopened = await rig.Server.NextSessionAsync();
        Assert.Contains("/market/match:BTC-USDT", await reopened.ReceiveTextAsync(), StringComparison.Ordinal);
        await reopened.SendTextAsync(KucoinPayloads.Match);
        Assert.Equal(_btc, Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync()).MarketKey);
    }
}
