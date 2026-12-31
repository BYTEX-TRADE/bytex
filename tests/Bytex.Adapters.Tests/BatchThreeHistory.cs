using System.Text.Json;
using Bytex.Adapters.Binance;
using Bytex.Adapters.Bitget;
using Bytex.Adapters.Bybit;
using Bytex.Adapters.Databento;
using Bytex.Adapters.Gate;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Kraken;
using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Okx;
using Bytex.Adapters.Tardis;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests;

public sealed class BatchThreeHistory
{
    [Theory]
    [InlineData("OKX")]
    [InlineData("Gate")]
    [InlineData("Bitget")]
    [InlineData("KuCoin")]
    [InlineData("KuCoinFutures")]
    public async Task Issue3424_BatchThree_NonTimeSamplingGetsADiagnosticBeforeHistory(string venue)
    {
        await using var server = new LoopbackServer(_ => StubResponse.Json("[]"));
        var pair = BinanceExecRig.Spot();
        CandleSeries ticks = new(pair.Id, new SamplingRule(27, SamplingMethod.Tick, PriceType.Last));
        using var okx = new OkxHttp(new OkxDataClientConfig { BaseUrlHttp = server.HttpBase });
        using var gate = new GateHttp(new GateDataClientConfig { BaseUrlHttp = server.HttpBase });
        using var bitget = new BitgetHttp(new BitgetDataClientConfig { BaseUrlHttp = server.HttpBase });
        using var kucoin = new KucoinHttp(new KucoinDataClientConfig
        {
            BaseUrlHttp = server.HttpBase,
            ProductType = venue == "KuCoinFutures" ? KucoinProductType.Futures : KucoinProductType.Spot,
        });
        UnixNanos now = TestTradingRuntime.Now;
        var error = await Assert.ThrowsAsync<ArgumentException>(() => venue switch
        {
            "OKX" => OkxHistory.FetchBarsAsync(okx, pair, ticks, null, null, 2, now),
            "Gate" => GateHistory.FetchBarsAsync(gate, pair, ticks, null, null, 2, now),
            "Bitget" => BitgetHistory.FetchBarsAsync(bitget, pair, ticks, null, null, 2, now),
            _ => KucoinHistory.FetchBarsAsync(kucoin, pair, ticks, null, null, 2, now),
        });
        Assert.Equal("candleSeries", error.ParamName);
        Assert.Contains("time", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Issue4967_BatchThree_EmptyFundingLimitSkipsBybit(int limit)
    {
        await using var server = new LoopbackServer(_ => StubResponse.Json("""{"retCode":0,"result":{"list":[]}}"""));
        using TestTradingRuntime runtime = new();
        var client = new BybitDataClient(new("BYBIT"), new() { BaseUrlHttp = server.HttpBase, ProductType = BybitProductType.Linear }, runtime.Services);
        try
        {
            RecordingDataSink sink = new();
            client.AttachSink(sink);
            var instrument = BybitExecRig.Perpetual();
            runtime.TradingRuntime.Cache.AddInstrument(instrument);
            var id = instrument.Id;
            await client.RequestAsync(Commands.RequestFundingRates(id, null, null, limit), default);
            var response = await sink.NextResponseAsync();
            Assert.Null(response.Error);
            Assert.Empty(response.Data);
            Assert.Empty(server.Requests);
        }
        finally { client.Dispose(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue4975_BatchThree_BybitRejectsEmptyWindowsBeforeWidening(bool future)
    {
        await using var server = new LoopbackServer(_ => StubResponse.Json("""{"retCode":0,"result":{"list":[]}}"""));
        using var http = new BybitHttp(new BybitDataClientConfig { BaseUrlHttp = server.HttpBase });
        var pair = BinanceExecRig.Spot();
        CandleSeries series = new(pair.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        var now = TestTradingRuntime.Now;
        var start = now.AddNanos(future ? 1 : -1);
        UnixNanos? end = future ? null : start.AddNanos(-1);
        Assert.Empty(await BybitHistory.FetchBarsAsync(http, pair, series, start, end, 2, now));
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData("BINANCE", "BTCUSDT")]
    [InlineData("BYBIT", "BTCUSDT")]
    [InlineData("HYPERLIQUID", "BTC-PERP")]
    [InlineData("OKX", "BTC-USDT")]
    public async Task History_excludes_candles_whose_close_exceeds_the_high(string venue, string symbol)
    {
        string response = venue switch
        {
            "BINANCE" => """[[60000,"100","101","99","100","2",119999],[120000,"100","101","99","200","2",179999]]""",
            "BYBIT" => """{"retCode":0,"result":{"list":[["120000","100","101","99","200","2","400"],["60000","100","101","99","100","2","200"]]}}""",
            "HYPERLIQUID" => """
                [{"s":"BTC","i":"1m","t":60000,"o":"100","h":"101","l":"99","c":"100","v":"2"},
                 {"s":"BTC","i":"1m","t":120000,"o":"100","h":"101","l":"99","c":"200","v":"2"}]
                """,
            _ => """{"code":"0","data":[["120000","100","101","99","200","2","400","400","1"],["60000","100","101","99","100","2","200","200","1"]]}""",
        };
        await using var server = new LoopbackServer(_ => StubResponse.Json(response));
        var series = CandleSeries.Parse($"bx-candle:v2/{venue}/{symbol}/minute/1/last/provider");
        var instrument = new Core.Model.Instruments.CurrencyPair(new Core.Model.Instruments.InstrumentSpec
        {
            Id = series.MarketKey, RawSymbol = new Symbol(symbol), AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot, QuoteCurrency = Currencies.USDT, BaseCurrency = Currencies.BTC,
            PricePrecision = 2, PriceIncrement = new Price(0.01m, 2), SizePrecision = 3, SizeIncrement = new Quantity(0.001m, 3),
        });
        using var binance = new BinanceHttp(new BinanceDataClientConfig { BaseUrlHttp = server.HttpBase });
        using var bybit = new BybitHttp(new BybitDataClientConfig { BaseUrlHttp = server.HttpBase, ProductType = BybitProductType.Spot });
        using var hyperliquid = new HyperliquidHttp(new HyperliquidDataClientConfig { BaseUrlHttp = server.HttpBase });
        using var okx = new OkxHttp(new OkxDataClientConfig { BaseUrlHttp = server.HttpBase });
        var start = UnixNanos.FromSeconds(60);
        var now = UnixNanos.FromSeconds(180);

        var bars = await (venue switch
        {
            "BINANCE" => BinanceHistory.FetchBarsAsync(binance, instrument, series, start, now, null, now),
            "BYBIT" => BybitHistory.FetchBarsAsync(bybit, instrument, series, start, now, null, now),
            "HYPERLIQUID" => HyperliquidHistory.FetchBarsAsync(hyperliquid, instrument, series, start, now, null, now),
            _ => OkxHistory.FetchBarsAsync(okx, instrument, series, start, now, null, now),
        });

        var bar = Assert.Single(bars);
        Assert.Equal(UnixNanos.FromSeconds(120), bar.EventTime);
        Assert.Equal(100m, bar.Close.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    public async Task Issue4646_BatchThree_RecentFundingAvoidsAncientPagesEvenAcrossGaps(int missingHours)
    {
        using TestTradingRuntime runtime = new();
        var client = new HyperliquidDataClient(new("HYPERLIQUID"), new() { BaseUrlHttp = OfflineVenue.Origin }, runtime.Services);
        try
        {
            var http = OfflineVenue.Read<HyperliquidHttp>(client, "_http");
            var venue = OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(http, "_http"));
            const long hour = 3600000;
            long newest = TestTradingRuntime.Now.ToMilliseconds() - missingHours * hour;
            long[] times = Enumerable.Range(0, 10000).Select(i => newest - (9999 - i) * hour).ToArray();
            int pages = 0;
            venue.Respond = (_, body) =>
            {
                pages++;
                using var request = JsonDocument.Parse(body);
                long from = request.RootElement.GetProperty("startTime").GetInt64();
                long to = request.RootElement.GetProperty("endTime").GetInt64();
                return JsonSerializer.Serialize(times.Where(t => t >= from && t <= to).Take(HyperliquidVenue.FundingPage)
                    .Select(t => new { time = t, fundingRate = "0.001" }));
            };

            RecordingDataSink sink = new();
            client.AttachSink(sink);
            var key = MarketKey.Parse("bx-market:v2/HYPERLIQUID/BTC-PERP");
            await client.RequestAsync(Commands.RequestFundingRates(key, null, TestTradingRuntime.Now, 3), default);
            var reply = await sink.NextResponseAsync();
            Assert.Null(reply.Error);
            Assert.Equal(times.TakeLast(3), reply.Data.Cast<FundingRateUpdate>().Select(t => t.EventTime.ToMilliseconds()));
            Assert.InRange(pages, 1, 5);
        }
        finally { client.Dispose(); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Issue5136_BatchThree_DatabentoEmptyHalfOpenRangesCauseNoRequests(int offset)
    {
        await using var server = new LoopbackServer(_ => StubResponse.Json("ts_event,price\n"));
        using TestTradingRuntime runtime = new();
        var pair = BinanceExecRig.Spot();
        runtime.TradingRuntime.Cache.AddInstrument(pair);
        var client = new DatabentoDataClient(new("DB"), new() { Dataset = "sample", ApiKey = "sample", BaseUrl = server.HttpBase }, runtime.Services);
        try
        {
            var start = TestTradingRuntime.Now;
            var end = start.AddNanos(offset);
            CandleSeries minute = new(pair.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
            Assert.Empty(await client.LoadTradesAsync(pair.Id, "BTCUSDT", start, end));
            Assert.Empty(await client.LoadQuotesAsync(pair.Id, "BTCUSDT", start, end));
            Assert.Empty(await client.LoadBarsAsync(minute, "BTCUSDT", start, end));
            Assert.Empty(server.Requests);
        }
        finally { client.Dispose(); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("broken")]
    [InlineData("file:///data")]
    [InlineData("https://offline.invalid/v1?mode=test")]
    [InlineData("https://offline.invalid/v1#path")]
    public void Issue5157_BatchThree_TardisBaseUrlDiagnostic(string? origin)
    {
        using TestTradingRuntime runtime = new();
        var error = Assert.ThrowsAny<ArgumentException>(() =>
        {
            var client = new TardisDataClient(new("TD"), new() { BaseUrl = origin!, ApiKey = "sample" }, runtime.Services);
            client.Dispose();
        });
        Assert.Contains("BaseUrl", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Issue5157_BatchThree_TardisKeepsTheDatasetRoot()
    {
        await using var server = new LoopbackServer(_ => StubResponse.Error(404, "absent"));
        using TestTradingRuntime runtime = new();
        var pair = BinanceExecRig.Spot();
        runtime.TradingRuntime.Cache.AddInstrument(pair);
        var client = new TardisDataClient(new("TD"), new() { BaseUrl = server.HttpBase.TrimEnd('/') + "/v1/", ApiKey = "sample" }, runtime.Services);
        try
        {
            await client.LoadTradesAsync(pair.Id, TestTradingRuntime.Now.AddNanos(-1), TestTradingRuntime.Now, null, default);
            Assert.Equal("/v1/binance/trades/2023/11/14/BTCUSDT.csv.gz", Assert.Single(server.Requests).Path);
        }
        finally { client.Dispose(); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void Issue5317_BatchThree_RejectUnusableDatasetMappings(string? value)
    {
        var pair = BinanceExecRig.Spot();
        var config = new TardisDataClientConfig
        {
            ExchangeMap = value is null ? null! : new Dictionary<string, string> { ["BINANCE:Spot"] = value },
        };
        var error = Assert.Throws<InvalidOperationException>(() => config.DatasetFor(pair));
        Assert.Contains("dataset", error.Message, StringComparison.OrdinalIgnoreCase);
        var good = new TardisDataClientConfig { ExchangeMap = new Dictionary<string, string> { ["BINANCE:Spot"] = "spot-custom" } };
        Assert.Equal("spot-custom", good.DatasetFor(pair));
    }

    [Fact]
    public async Task Issue5407_BatchThree_TardisSkipsReversedSameDayRange()
    {
        await using var server = new LoopbackServer(_ => StubResponse.Error(404, "absent"));
        using TestTradingRuntime runtime = new();
        var pair = BinanceExecRig.Spot();
        runtime.TradingRuntime.Cache.AddInstrument(pair);
        var client = new TardisDataClient(new("TD"), new() { BaseUrl = server.HttpBase, ApiKey = "sample" }, runtime.Services);
        try
        {
            Assert.Empty(await client.LoadTradesAsync(pair.Id, TestTradingRuntime.Now, TestTradingRuntime.Now.AddNanos(-1), null, default));
            Assert.Empty(server.Requests);
        }
        finally { client.Dispose(); }
    }
}
