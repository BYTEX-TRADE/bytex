using Bytex.Adapters.Gate;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
namespace Bytex.Adapters.Tests.Gate;

public sealed partial class GateDataClientTests
{
    [Theory]
    [InlineData(GateProductType.Spot)]
    [InlineData(GateProductType.Futures)]
    public async Task Issue4459_Reopening_a_product_restores_its_trade_feed(GateProductType product)
    {
        await using Rig rig = await ConnectAsync(product);
        var market = MarketKey.Parse("bx-market:v2/GATE/BTC_USDT");
        await rig.Client.SubscribeAsync(Commands.Trades(market), CancellationToken.None);
        await rig.Session.ReceiveTextAsync();

        await rig.Client.DisconnectAsync(CancellationToken.None);
        await rig.Client.ConnectAsync(CancellationToken.None);
        var reopened = await rig.Server.NextSessionAsync();
        Assert.Contains(product == GateProductType.Spot ? "spot.trades" : "futures.trades", await reopened.ReceiveTextAsync(), StringComparison.Ordinal);
        await reopened.SendTextAsync(product == GateProductType.Spot ? GatePayloads.SpotTrade : GatePayloads.FuturesTrade);
        Assert.Equal(market, Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync()).MarketKey);
    }
}
