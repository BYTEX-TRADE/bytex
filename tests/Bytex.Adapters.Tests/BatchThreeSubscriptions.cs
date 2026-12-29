using Bytex.Adapters.Binance;
using Bytex.Adapters.Bitget;
using Bytex.Adapters.Bybit;
using Bytex.Adapters.Gate;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Okx;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Adapters.Tests;

public sealed class BatchThreeSubscriptions
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue4689_BatchThree_OkxRejectsUnknownIntervalsAndKeepsWorking(bool subscribe)
    {
        int failures = await Exercise(s => new OkxDataClient(new("OKX"), new(), s.Services),
            "_businessTopics", "OKX/BTC-USDT", subscribe);
        Assert.Equal(subscribe ? 1 : 0, failures);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue4928_BatchThree_BybitRejectsUnknownIntervalsAndKeepsWorking(bool subscribe)
    {
        int failures = await Exercise(s => new BybitDataClient(new("BYBIT"), new(), s.Services),
            "_topics", "BYBIT/BTCUSDT", subscribe);
        Assert.Equal(subscribe ? 1 : 0, failures);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue4930_BatchThree_BinanceRejectsUnknownIntervalsAndKeepsWorking(bool subscribe)
    {
        int failures = await Exercise(s => new BinanceDataClient(new("BINANCE"), new(), s.Services),
            "_streams", "BINANCE/BTCUSDT", subscribe);
        Assert.Equal(subscribe ? 1 : 0, failures);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue4932_BatchThree_HyperliquidRejectsUnknownIntervalsAndKeepsWorking(bool subscribe)
    {
        int failures = await Exercise(s => new HyperliquidDataClient(new("HYPERLIQUID"), new(), s.Services),
            "_subscriptions", "HYPERLIQUID/BTC-PERP", subscribe);
        Assert.Equal(subscribe ? 1 : 0, failures);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue5041_BatchThree_BitgetRejectsUnknownIntervalsAndKeepsWorking(bool subscribe)
    {
        int failures = await Exercise(s => new BitgetDataClient(new("BITGET"), new(), s.Services),
            "_subscriptions", "BITGET/BTCUSDT", subscribe);
        Assert.Equal(subscribe ? 1 : 0, failures);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue5077_BatchThree_GateRejectsUnknownIntervalsAndKeepsWorking(bool subscribe)
    {
        int failures = await Exercise(s => new GateDataClient(new("GATE"), new(), s.Services),
            "_subscriptions", "GATE/BTC_USDT", subscribe);
        Assert.Equal(subscribe ? 1 : 0, failures);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue5077_BatchThree_GateFuturesRejectsUnknownIntervalsAndKeepsWorking(bool subscribe)
    {
        int failures = await Exercise(s => new GateFuturesDataClient(new("GATEFUTURES"), new() { ProductType = GateProductType.Futures }, s.Services),
            "_subscriptions", "GATE/BTC_USDT-PERP", subscribe);
        Assert.Equal(subscribe ? 1 : 0, failures);
    }

    private static async Task<int> Exercise(Func<TestTradingRuntime, IDataClient> create, string field, string market, bool subscribe)
    {
        using TestTradingRuntime runtime = new();
        IDataClient client = create(runtime);
        try
        {
            RecordingDataSink sink = new();
            client.AttachSink(sink);
            var bad = Commands.Bars(CandleSeries.Parse($"bx-candle:v2/{market}/minute/17/last/provider"));
            var good = Commands.Bars(CandleSeries.Parse($"bx-candle:v2/{market}/minute/1/last/provider"));
            Task Remove(SubscribeBars command) =>
                client.UnsubscribeAsync(new UnsubscribeBars(command.CandleSeries, null, Guid.NewGuid(), TestTradingRuntime.Now), default);

            // Inspect the actual topics retained for reconnect. No external socket is opened.
            var topics = OfflineVenue.Read<System.Collections.IEnumerable>(client, field);
            if (subscribe)
            {
                await client.SubscribeAsync(bad, default);
                var failure = Assert.Single(sink.SubscriptionFailures);
                Assert.Equal(bad, failure.Command);
                Assert.False(string.IsNullOrWhiteSpace(failure.Reason));
            }
            else
            {
                await Remove(bad);
                Assert.Empty(sink.SubscriptionFailures);
            }

            Assert.Empty(topics);
            await client.SubscribeAsync(good, default);
            object? held = Assert.Single(topics);
            await Remove(bad);
            Assert.Equal(held, Assert.Single(topics));
            await Remove(good);
            Assert.Empty(topics);
            return sink.SubscriptionFailures.Count;
        }
        finally
        {
            client.Dispose();
        }
    }
}
