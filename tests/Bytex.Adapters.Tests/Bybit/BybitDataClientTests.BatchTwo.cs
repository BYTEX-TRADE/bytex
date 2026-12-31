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
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue3541_BatchTwo_RepeatedPageCursorStopsTheProvider(bool risk)
    {
        int calls = 0;
        await using var server = new LoopbackServer(request =>
        {
            bool repeat = request.Path == (risk ? BybitVenue.RiskLimitPath : "/v5/market/instruments-info");
            string cursor = repeat && ++calls <= 2 ? "cycle" : "";
            return StubResponse.Json(BybitPayloads.Envelope(JsonSerializer.Serialize(new
            {
                list = Array.Empty<string>(), nextPageCursor = cursor,
            })));
        });
        using var http = new BybitHttp(new BybitDataClientConfig { BaseUrlHttp = server.HttpBase, ProductType = BybitProductType.Linear });
        var provider = new BybitInstrumentProvider(http, BybitProductType.Linear);
        await Assert.ThrowsAsync<InvalidDataException>(() => provider.LoadAllAsync(default));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Issue4571_BatchTwo_FractionalStartExcludesThePriorSettlement()
    {
        await using var rig = new Rig(fundingAtVenue: 2);
        using var http = new BybitHttp(new BybitDataClientConfig { BaseUrlHttp = rig.Server.HttpBase, ProductType = BybitProductType.Linear });
        var start = DateTimeOffset.FromUnixTimeMilliseconds(FundingAt(0));
        Assert.Equal(2, (await BybitHistory.FetchFundingRatesAsync(http, _perp, start, start.AddHours(9))).Count);
        var later = await BybitHistory.FetchFundingRatesAsync(http, _perp, start.AddTicks(1000), start.AddHours(9));
        Assert.Equal(FundingAt(1), Assert.Single(later).EventTime.ToMilliseconds());
    }

    [Fact]
    public async Task Issue4844_BatchTwo_ForeignSettlementCannotMoveTheFundingCursor()
    {
        int pages = 0;
        await using var server = new LoopbackServer(_ =>
        {
            int[] stamps = ++pages == 1 ? Enumerable.Range(1, BybitVenue.FundingPage).Reverse().ToArray() : [1];
            var list = stamps.Select(i => new
            {
                symbol = pages == 1 && i == 1 ? "ETHUSDT" : "BTCUSDT",
                fundingRate = pages == 1 && i == 1 ? "0.91" : "0.01",
                fundingRateTimestamp = FundingAt(i).ToString(CultureInfo.InvariantCulture),
            });
            return StubResponse.Json(BybitPayloads.Envelope(JsonSerializer.Serialize(new { list })));
        });
        using var http = new BybitHttp(new BybitDataClientConfig { BaseUrlHttp = server.HttpBase, ProductType = BybitProductType.Linear });
        var rates = await BybitHistory.FetchFundingRatesAsync(http, _perp,
            DateTimeOffset.FromUnixTimeMilliseconds(FundingAt(1)),
            DateTimeOffset.FromUnixTimeMilliseconds(FundingAt(BybitVenue.FundingPage)));
        Assert.Equal(2, pages);
        Assert.Equal(BybitVenue.FundingPage, rates.Count);
        Assert.All(rates, r => Assert.Equal(0.01m, r.Rate));
    }

    [Fact]
    public async Task Issue4362_BatchTwo_ReacquiredTopicsDoNotUseTheReleasedSnapshot()
    {
        await using var rig = await new Rig().ConnectAsync();
        async Task Subscribe()
        {
            await rig.Client.SubscribeAsync(Commands.Quotes(_perp), default);
            await rig.Client.SubscribeAsync(new SubscribeFundingRates(_perp, null, Guid.NewGuid(), TestTradingRuntime.Now), default);
        }

        await Subscribe();
        await rig.Session.SendTextAsync(BybitPayloads.TopOfBookSnapshot);
        await rig.Session.SendTextAsync(BybitPayloads.TickerSnapshot);
        Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
        Assert.IsType<MarkPriceUpdate>(await rig.Sink.NextDataAsync());
        Assert.IsType<IndexPriceUpdate>(await rig.Sink.NextDataAsync());
        Assert.NotNull(Assert.IsType<FundingRateUpdate>(await rig.Sink.NextDataAsync()).NextFundingTime);
        await rig.Client.UnsubscribeAsync(new UnsubscribeQuoteTicks(_perp, null, Guid.NewGuid(), TestTradingRuntime.Now), default);
        await rig.Client.UnsubscribeAsync(new UnsubscribeFundingRates(_perp, null, Guid.NewGuid(), TestTradingRuntime.Now), default);
        await Subscribe();
        await rig.Session.SendTextAsync("""
            {"topic":"orderbook.1.BTCUSDT","type":"delta","data":{"s":"BTCUSDT","b":[["12100","1"]],"a":[]}}
            """);
        await rig.Session.SendTextAsync("""
            {"topic":"tickers.BTCUSDT","type":"delta","data":{"symbol":"BTCUSDT","fundingRate":"0.02"}}
            """);
        Assert.Null(Assert.IsType<FundingRateUpdate>(await rig.Sink.NextDataAsync()).NextFundingTime);
        await rig.Session.SendTextAsync(BybitPayloads.TopOfBookSnapshot);
        Assert.Equal(16493.5m, Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync()).Bid.Value);
    }

    [Fact]
    public async Task Issue4683_BatchTwo_ZeroAndBlankReferencesAreIgnored()
    {
        await using var rig = await new Rig().ConnectAsync();
        await rig.Session.SendTextAsync("""
            {"topic":"tickers.BTCUSDT","type":"delta","data":{"symbol":"BTCUSDT","markPrice":"0","indexPrice":"0"}}
            """);
        await rig.Session.SendTextAsync("""
            {"topic":"tickers.BTCUSDT","type":"delta","data":{"symbol":"BTCUSDT","markPrice":""}}
            """);
        await rig.Session.SendTextAsync(BybitPayloads.TickerSnapshot);
        Assert.Equal(17217.3m, Assert.IsType<MarkPriceUpdate>(await rig.Sink.NextDataAsync()).Value.Value);
        Assert.Equal(17227.4m, Assert.IsType<IndexPriceUpdate>(await rig.Sink.NextDataAsync()).Value.Value);
    }

    [Fact]
    public async Task Issue5093_BatchTwo_SnapshotSkipsZeroLevelsAndEmptyDeltaPublishesNothing()
    {
        await using var rig = await new Rig().ConnectAsync();
        await rig.Session.SendTextAsync("""
            {"topic":"orderbook.50.BTCUSDT","type":"snapshot","data":{"s":"BTCUSDT","seq":7,"b":[["91","1"],["90","0"]],"a":[["94","0"]]}}
            """);
        await rig.Session.SendTextAsync("""
            {"topic":"orderbook.50.BTCUSDT","type":"delta","data":{"s":"BTCUSDT","seq":8,"b":[],"a":[]}}
            """);
        await rig.Session.SendTextAsync(BybitPayloads.PublicTrades);
        var depth = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        Assert.Equal(new[] { BookAction.Clear, BookAction.Add }, depth.Deltas.Select(d => d.Action));
        Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue5266_BatchTwo_TradePriceAndSizeMustBothBePositive(bool socket)
    {
        await using var rig = await new Rig().ConnectAsync();
        var rows = new[] { ("0", "1"), ("100", "0"), ("101", "2") }.Select((pair, i) => new
        {
            p = pair.Item1, v = pair.Item2, price = pair.Item1, size = pair.Item2,
            s = "BTCUSDT", symbol = "BTCUSDT", i = $"e{i}", execId = $"e{i}",
            T = FirstOpenMs, time = FirstOpenMs.ToString(CultureInfo.InvariantCulture), side = "Buy",
        }).ToArray();
        TradeTick tick;
        if (socket)
        {
            await rig.Session.SendTextAsync(JsonSerializer.Serialize(new { topic = "publicTrade.BTCUSDT", data = rows }));
            tick = Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync());
        }
        else
        {
            rig.Server.Handler = _ => StubResponse.Json(BybitPayloads.Envelope(JsonSerializer.Serialize(new { list = rows })));
            await rig.Client.RequestAsync(Commands.RequestTrades(_perp, limit: 3), default);
            tick = Assert.IsType<TradeTick>(Assert.Single((await rig.Sink.NextResponseAsync()).Data));
        }

        Assert.Equal(("e2", 101m, 2m), (tick.TradeId.Value, tick.Price.Value, tick.Size.Value));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1000)]
    public async Task Issue5586_BatchTwo_DeepBookIsNeverSilentlyCapped(int depth)
    {
        await using var rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Book(_perp, depth), default);
        Assert.Equal("subscribe orderbook.1000.BTCUSDT", await rig.NextControlMessageAsync());
        await rig.Client.UnsubscribeAsync(new UnsubscribeOrderBookDeltas(_perp, null, Guid.NewGuid(), TestTradingRuntime.Now), default);
        Assert.Equal("unsubscribe orderbook.1000.BTCUSDT", await rig.NextControlMessageAsync());
        await rig.Client.SubscribeAsync(Commands.Book(_perp, 1001), default);
        Assert.Single(rig.Sink.SubscriptionFailures);
    }

    [Fact]
    public async Task Issue5822_BatchTwo_OptionReferencePricesAreIndependentOfPremiumTick()
    {
        await using var rig = await new Rig(type: BybitProductType.Option, instrumentsAtVenue: BybitPayloads.OptionInstruments).ConnectAsync();
        await rig.Session.SendTextAsync("""
            {"topic":"tickers.BTC-25JUN27-106000-P-USDT","type":"snapshot","data":{
              "symbol":"BTC-25JUN27-106000-P-USDT","markPrice":"1.25","indexPrice":"30001.37"}}
            """);
        Assert.Equal(1.25m, Assert.IsType<MarkPriceUpdate>(await rig.Sink.NextDataAsync()).Value.Value);
        Assert.Equal(30001.37m, Assert.IsType<IndexPriceUpdate>(await rig.Sink.NextDataAsync()).Value.Value);
    }
}
