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
    public async Task Issue3919_BatchTwo_BidSeriesCannotDisplaceTradeSubscription()
    {
        await using var rig = await new Rig().ConnectAsync();
        var last = new CandleSeries(rig.Btc, _minute);
        var bid = new CandleSeries(rig.Btc, _minute with { PriceType = PriceType.Bid });
        await rig.Client.SubscribeAsync(Commands.Bars(last), default);
        await rig.NextSubscriptionAsync();
        var unsupported = Commands.Bars(bid);
        await rig.Client.SubscribeAsync(unsupported, default);
        await rig.Client.UnsubscribeAsync(new UnsubscribeBars(bid, null, Guid.NewGuid(), TestTradingRuntime.Now), default);
        Assert.Equal(unsupported, Assert.Single(rig.Sink.SubscriptionFailures).Item1);
        await rig.Session.SendTextAsync(HyperliquidPayloads.CandleChannel);
        await rig.Session.SendTextAsync(HyperliquidPayloads.CandleChannelNext);
        Assert.Equal(last, Assert.IsType<Bar>(await rig.Sink.NextDataAsync()).CandleSeries);
    }

    [Fact]
    public async Task Issue4936_BatchTwo_NoPlaceholderPricesAndAnExplicitZeroFundingRate()
    {
        await using var rig = await new Rig().ConnectAsync();
        await rig.Session.SendTextAsync("""
            {"channel":"activeAssetCtx","data":{"coin":"BTC","ctx":{"funding":"","markPx":"","oraclePx":"0"}}}
            """);
        await rig.Session.SendTextAsync("""
            {"channel":"activeAssetCtx","data":{"coin":"BTC","ctx":{"funding":"0","markPx":"0","oraclePx":""}}}
            """);
        await rig.Session.SendTextAsync(HyperliquidPayloads.BboChannel);
        Assert.Equal(0m, Assert.IsType<FundingRateUpdate>(await rig.Sink.NextDataAsync()).Rate);
        Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
    }

    [Fact]
    public async Task Issue4983_BatchTwo_BothSidesAndSizesMustBePositive()
    {
        await using var rig = await new Rig().ConnectAsync();
        foreach (string field in new[] { "83757.0", "83758.0", "22.61305", "0.00016" })
        {
            await rig.Session.SendTextAsync(HyperliquidPayloads.BboChannel.Replace(field, "0", StringComparison.Ordinal));
        }

        await rig.Session.SendTextAsync(HyperliquidPayloads.BboChannel);
        var q = Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
        Assert.Equal((83757m, 83758m, 22.61305m, 0.00016m), (q.Bid.Value, q.Ask.Value, q.BidSize.Value, q.AskSize.Value));
    }

    [Fact]
    public async Task Issue5275_BatchTwo_InvalidNewerTradeCannotSuppressOlderRealTrade()
    {
        await using var rig = await new Rig().ConnectAsync();
        await rig.Session.SendTextAsync("""
            {"channel":"trades","data":[
            {"coin":"BTC","side":"B","px":"101","sz":"0","time":1790358605001,"tid":7},
            {"coin":"BTC","side":"B","px":"bad","sz":"1","time":1790358605002,"tid":8}]}
            """);
        await rig.Session.SendTextAsync("""
            {"channel":"trades","data":[
            {"coin":"BTC","side":"B","px":"99","sz":"1","time":1790358605000,"tid":6},
            {"coin":"BTC","side":"B","px":"99","sz":"1","time":1790358605000,"tid":6}]}
            """);
        await rig.Session.SendTextAsync(HyperliquidPayloads.BboChannel);
        Assert.Equal(99m, Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync()).Price.Value);
        Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
    }

    [Fact]
    public async Task Issue5277_BatchTwo_ZeroPriceIsNeitherDepthNorBestAsk()
    {
        await using var rig = await new Rig().ConnectAsync();
        await rig.Session.SendTextAsync("""
            {"channel":"l2","data":{"s":{"coin":"BTC","time":1790358575700,"levels":[
            [{"px":"104","sz":"1"}],[{"px":"0","sz":"3"},{"px":"106","sz":"2"}]]}}}
            """);
        var quote = Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
        var depth = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        Assert.Equal((104m, 106m), (quote.Bid.Value, quote.Ask.Value));
        Assert.Equal(new[] { 104m, 106m }, depth.Deltas.Skip(1).Select(d => d.Order.Price.Value));
    }
}
