using System.Text.Json;
using Bytex.Adapters.Okx;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Okx;

public sealed partial class OkxDataClientTests
{
    [Fact]
    public async Task Issue3483_Two_matches_at_one_price_use_individual_trade_ids_on_the_business_socket()
    {
        await using Rig rig = new();
        await rig.ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Trades(_pair), default);
        await rig.Client.SubscribeAsync(Commands.Bars(_pairBars), default);
        Assert.Equal(("trades-all", "BTC-USDT"), Subscription(await rig.Business.ReceiveTextAsync()));
        Assert.Equal(("candle1m", "BTC-USDT"), Subscription(await rig.Business.ReceiveTextAsync()));
        await rig.Public.SendTextAsync("""
            {"arg":{"channel":"trades","instId":"BTC-USDT"},"data":[
              {"instId":"BTC-USDT","tradeId":"182","count":"2","px":"25000","sz":"0.002","side":"buy","ts":"1720000000000"}]}
            """);
        decimal size = 0m;
        foreach (string id in new[] { "181", "182" })
        {
            await rig.Business.SendTextAsync(JsonSerializer.Serialize(new
            {
                arg = new { channel = "trades-all", instId = "BTC-USDT" },
                data = new[] { new { instId = "BTC-USDT", tradeId = id, px = "25000", sz = "0.001", side = "buy", ts = "1720000000000" } },
            }));
            var tick = Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync());
            Assert.Equal(id, tick.TradeId.Value);
            size += tick.Size.Value;
        }
        Assert.Equal(0.002m, size);
        await rig.Client.UnsubscribeAsync(new UnsubscribeTradeTicks(_pair, null, Guid.NewGuid(), TestTradingRuntime.Now), default);
        var unsubscribe = await rig.Business.ReceiveTextAsync();
        Assert.Equal("unsubscribe", Op(unsubscribe));
        Assert.Equal(("trades-all", "BTC-USDT"), Subscription(unsubscribe));
    }
}
