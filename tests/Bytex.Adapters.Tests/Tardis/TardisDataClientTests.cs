using System.IO.Compression;
using System.Text;
using Bytex.Adapters.Tardis;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Tardis;

// Why: Tardis files feed backtests. Column order (ask before bid in quotes!), microsecond timestamps, the
// per-day file layout and the exchange naming must all be right or the backtest silently runs on wrong data.
// Files follow the documented datasets CSV format and are served gzip-compressed by a stub on 127.0.0.1.
public sealed partial class TardisDataClientTests : IDisposable
{
    private const string TradesCsv =
        "exchange,symbol,timestamp,local_timestamp,id,side,price,amount\n" +
        "binance-futures,BTCUSDT,1585699200245000,1585699200355684,356714548,sell,6409.87,0.011\n" +
        "binance-futures,BTCUSDT,1585699200490000,1585699200597389,356714549,buy,6409.88,1.215\n" +
        "binance-futures,BTCUSDT,1585699201000000,1585699201100000,356714550,unknown,6410.00,0.500\n";

    private const string QuotesCsv =
        "exchange,symbol,timestamp,local_timestamp,ask_amount,ask_price,bid_price,bid_amount\n" +
        "binance-futures,BTCUSDT,1585699200245000,1585699200355684,2.5,6409.9,6409.8,1.25\n";

    private const string BookCsv =
        "exchange,symbol,timestamp,local_timestamp,is_snapshot,side,price,amount\n" +
        "binance-futures,BTCUSDT,1585699200245000,1585699200355684,true,bid,6409.8,1.25\n" +
        "binance-futures,BTCUSDT,1585699200245000,1585699200355684,true,ask,6409.9,2.5\n" +
        "binance-futures,BTCUSDT,1585699200345000,1585699200455684,false,bid,6409.8,0\n" +
        "binance-futures,BTCUSDT,1585699200345000,1585699200455684,false,ask,6409.9,3.75\n";

    private static readonly UnixNanos _dayStart = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2020, 4, 1, 0, 0, 0, TimeSpan.Zero));
    private static readonly MarketKey _perpId = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP");

    [Fact]
    public async Task Incremental_files_start_at_a_snapshot_and_clear_on_reconnect_or_next_day()
    {
        const string rows = """
            exchange,symbol,timestamp,local_timestamp,is_snapshot,side,price,amount
            x,s,1585699200200000,1585699200200000,false,bid,105,1
            x,s,1585699200300000,1585699200300000,true,bid,100,2
            x,s,1585699200300000,1585699200300000,true,ask,101,2
            x,s,1585699200400000,1585699200400000,false,bid,100,3
            x,s,1585699200500000,1585699200500000,true,bid,97,5
            """;
        const string next = """
            exchange,symbol,timestamp,local_timestamp,is_snapshot,side,price,amount
            x,s,1585785600010000,1585785600010000,false,bid,115,3
            x,s,1585785600020000,1585785600020000,true,bid,98,1
            """;
        await using LoopbackServer server = new(r => StubResponse.Binary(Gzip(r.Path.Contains("/01/", StringComparison.Ordinal) ? rows : next)));
        var (runtime, client, _) = Client(server);
        using var owner = runtime;
        try
        {
            var data = await client.LoadBookDeltasAsync(_perpId, _dayStart, _dayStart.Add(TimeSpan.FromHours(25)), CancellationToken.None);
            var deltas = data.Cast<OrderBookDelta>().ToList();
            Assert.Equal([BookAction.Add, BookAction.Add, BookAction.Update, BookAction.Clear, BookAction.Add, BookAction.Clear, BookAction.Add],
                deltas.Select(d => d.Action));
            Assert.Equal([100m, 101m, 100m, 97m, 98m], deltas.Where(d => d.Action != BookAction.Clear).Select(d => d.Order.Price.Value));
            Assert.Equal(Enumerable.Range(1, 7).Select(i => (ulong)i), deltas.Select(d => d.Sequence));
        }
        finally
        {
            client.Dispose();
        }
    }

    [Fact]
    public async Task Partial_day_rebuilds_surviving_levels_before_the_first_update()
    {
        string rows = BookCsv + "x,s,1585699200600000,1585699200600000,false,bid,6409.7,2\n";
        await using LoopbackServer server = new(_ => StubResponse.Binary(Gzip(rows)));
        var (runtime, client, _) = Client(server);
        using var owner = runtime;
        try
        {
            var start = _dayStart.Add(TimeSpan.FromMilliseconds(500));
            var data = await client.LoadBookDeltasAsync(_perpId, start, _dayStart.Add(TimeSpan.FromMinutes(1)), CancellationToken.None);
            var deltas = data.Cast<OrderBookDelta>().ToList();
            Assert.Equal([BookAction.Add, BookAction.Update], deltas.Select(d => d.Action));
            Assert.Equal(OrderSide.Sell, deltas[0].Order.Side);
            Assert.Equal(3.75m, deltas[0].Order.Size.Value);
            Assert.All(deltas, d => Assert.True(d.EventTime >= start));
        }
        finally
        {
            client.Dispose();
        }
    }

    [Theory]
    [InlineData("OKX", "contractValue", "0.01")]
    [InlineData("GATE", "contractMultiplier", "0.0001")]
    [InlineData("KUCOIN", "contractMultiplier", "0.001")]
    public async Task Every_loader_respects_contract_units_and_nonmonotonic_exchange_time(string venue, string property, string value)
    {
        await using LoopbackServer server = new(r =>
        {
            string fields = r.Path switch
            {
                var p when p.Contains("/trades/", StringComparison.Ordinal) => "91,buy,36,3",
                var p when p.Contains("/quotes/", StringComparison.Ordinal) => "4,37,36,3",
                var p when p.Contains("/book_snapshot_25/", StringComparison.Ordinal) => "37,4,36,3",
                _ => "true,bid,36,3",
            };
            return StubResponse.Binary(Gzip("header\nx,s,1585699200510000,1585699200520000," + fields
                + "\nx,s,1585699200410000,1585699200530000," + fields + "\n"));
        });
        var (runtime, client, _) = Client(server);
        using var owner = runtime;
        try
        {
            var id = MarketKey.Parse("bx-market:v2/" + venue + "/BTCUSDT-PERP");
            runtime.TradingRuntime.Cache.AddInstrument(new CryptoPerpetual(new InstrumentSpec
            {
                Id = id,
                RawSymbol = new Symbol("BTCUSDT"),
                AssetClass = AssetClass.Crypto,
                InstrumentClass = InstrumentClass.Swap,
                QuoteCurrency = Currencies.USDT,
                BaseCurrency = Currencies.BTC,
                SettlementCurrency = Currencies.USDT,
                PricePrecision = 2,
                SizePrecision = 4,
                PriceIncrement = new Price(0.01m, 2),
                SizeIncrement = new Quantity(0.0001m, 4),
                Info = new Dictionary<string, string>(StringComparer.Ordinal) { [property] = value },
            }));
            var end = _dayStart.Add(TimeSpan.FromMilliseconds(500));
            var trade = Assert.IsType<TradeTick>(Assert.Single(await client.LoadTradesAsync(id, _dayStart, end, null, CancellationToken.None)));
            var quote = Assert.IsType<QuoteTick>(Assert.Single(await client.LoadQuotesAsync(id, _dayStart, end, null, CancellationToken.None)));
            var depth = Assert.IsType<OrderBookDepth>(Assert.Single(await client.LoadBookSnapshotsAsync(id, _dayStart, end, null, CancellationToken.None)));
            var delta = Assert.IsType<OrderBookDelta>(Assert.Single(await client.LoadBookDeltasAsync(id, _dayStart, end, CancellationToken.None)));
            decimal step = decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(step * 3, trade.Size.Value);
            Assert.Equal((step * 3, step * 4), (quote.BidSize.Value, quote.AskSize.Value));
            Assert.Equal((step * 3, step * 4), (depth.Bids[0].Size.Value, depth.Asks[0].Size.Value));
            Assert.Equal(step * 3, delta.Order.Size.Value);
        }
        finally
        {
            client.Dispose();
        }
    }

    private readonly string _cacheDirectory = Path.Combine(Path.GetTempPath(), "bytex-tardis-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_cacheDirectory))
        {
            Directory.Delete(_cacheDirectory, recursive: true);
        }
    }

    private static byte[] Gzip(string text)
    {
        using MemoryStream buffer = new();
        using (GZipStream gzip = new(buffer, CompressionLevel.Fastest))
        {
            gzip.Write(Encoding.UTF8.GetBytes(text));
        }

        return buffer.ToArray();
    }

    private static CryptoPerpetual Perpetual(string raw = "BTCUSDT") => new(new InstrumentSpec
    {
        Id = _perpId,
        RawSymbol = new Symbol(raw),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
    });

    private static (TestTradingRuntime TradingRuntime, TardisDataClient Client, RecordingDataSink Sink) Client(LoopbackServer server, string? cacheDirectory = null, string basePath = "/v1")
    {
        TestTradingRuntime tradingRuntime = new();
        tradingRuntime.TradingRuntime.Cache.AddInstrument(Perpetual());
        TardisDataClient client = new(new ClientId("TARDIS"), new TardisDataClientConfig { ApiKey = "test-key", BaseUrl = server.HttpBase + basePath, CacheDirectory = cacheDirectory }, tradingRuntime.Services);
        RecordingDataSink sink = new();
        client.AttachSink(sink);
        return (tradingRuntime, client, sink);
    }

    [Fact]
    public async Task A_live_subscription_is_refused_outright_so_there_is_never_one_to_undo()
    {
        // The parity table says unsubscribing from this client is the base's do-nothing, and that it is correct here
        // rather than a gap. This is the reason, and it is only true while subscribing is refused: the moment this
        // client can hold a subscription, doing nothing to end one stops being right and the row has to change.
        await using LoopbackServer server = new(_ => StubResponse.Binary(Gzip(TradesCsv)));
        (TestTradingRuntime tradingRuntime, TardisDataClient client, RecordingDataSink sink) = Client(server);
        using TestTradingRuntime tradingRuntimeLifetime = tradingRuntime;
        SubscribeTradeTicks subscribe = new(_perpId, null, Guid.NewGuid(), TestTradingRuntime.Now);

        await client.SubscribeAsync(subscribe, CancellationToken.None).WaitAsync(Wait.Timeout);

        (SubscribeCommand refused, string reason) = Assert.Single(sink.SubscriptionFailures);
        Assert.Same(subscribe, refused);
        Assert.Contains("historical data only", reason, StringComparison.Ordinal);
        Assert.Empty(server.Requests);

        // And so unsubscribing asks nothing of anybody, which is the whole of the correct behaviour.
        await client.UnsubscribeAsync(new UnsubscribeTradeTicks(_perpId, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task Trades_are_downloaded_from_the_per_day_dataset_path_with_the_bearer_key_and_mapped_column_by_column()
    {
        await using LoopbackServer server = new(_ => StubResponse.Binary(Gzip(TradesCsv)));
        (TestTradingRuntime tradingRuntime, TardisDataClient client, _) = Client(server);
        using TestTradingRuntime tradingRuntimeLifetime = tradingRuntime;

        IReadOnlyList<IData> trades = await client.LoadTradesAsync(_perpId, _dayStart, _dayStart.Add(TimeSpan.FromHours(1)), null, CancellationToken.None).WaitAsync(Wait.Timeout);

        RecordedRequest request = Assert.Single(server.Requests);
        Assert.Equal("/v1/binance-futures/trades/2020/04/01/BTCUSDT.csv.gz", request.Path); // derivatives use the "-PERP" exchange mapping
        Assert.Equal("Bearer test-key", request.Header("Authorization"));
        Assert.Equal(3, trades.Count);
        TradeTick first = Assert.IsType<TradeTick>(trades[0]);
        Assert.Equal(_perpId, first.MarketKey);
        Assert.Equal(new Price(6409.87m, 2), first.Price);
        Assert.Equal(new Quantity(0.011m, 3), first.Size);
        Assert.Equal(AggressorSide.Seller, first.Aggressor);
        Assert.Equal(new TradeId("356714548"), first.TradeId);
        Assert.Equal(1_585_699_200_245_000_000L, first.EventTime.Value); // microseconds to nanoseconds
        Assert.Equal(1_585_699_200_355_684_000L, first.CreatedTime.Value);
        Assert.Equal(AggressorSide.Buyer, ((TradeTick)trades[1]).Aggressor);
        Assert.Equal(AggressorSide.None, ((TradeTick)trades[2]).Aggressor);
        client.Dispose();
    }

    [Fact]
    public async Task Quote_columns_are_read_in_the_tardis_order_ask_amount_ask_price_bid_price_bid_amount()
    {
        await using LoopbackServer server = new(_ => StubResponse.Binary(Gzip(QuotesCsv)));
        (TestTradingRuntime tradingRuntime, TardisDataClient client, _) = Client(server);
        using TestTradingRuntime tradingRuntimeLifetime = tradingRuntime;

        IReadOnlyList<IData> quotes = await client.LoadQuotesAsync(_perpId, _dayStart, _dayStart.Add(TimeSpan.FromHours(1)), null, CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Equal("/v1/binance-futures/quotes/2020/04/01/BTCUSDT.csv.gz", Assert.Single(server.Requests).Path);
        QuoteTick quote = Assert.IsType<QuoteTick>(Assert.Single(quotes));
        Assert.Equal(new Price(6409.80m, 2), quote.Bid);
        Assert.Equal(new Price(6409.90m, 2), quote.Ask);
        Assert.Equal(new Quantity(1.25m, 3), quote.BidSize);
        Assert.Equal(new Quantity(2.5m, 3), quote.AskSize);
        Assert.Equal(1_585_699_200_245_000_000L, quote.EventTime.Value);
        client.Dispose();
    }

    [Fact]
    public async Task Book_rows_become_add_update_and_delete_deltas_with_snapshot_flags_and_rising_sequence()
    {
        await using LoopbackServer server = new(_ => StubResponse.Binary(Gzip(BookCsv)));
        (TestTradingRuntime tradingRuntime, TardisDataClient client, _) = Client(server);
        using TestTradingRuntime tradingRuntimeLifetime = tradingRuntime;

        IReadOnlyList<IData> rows = await client.LoadBookDeltasAsync(_perpId, _dayStart, _dayStart.Add(TimeSpan.FromHours(1)), CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Equal("/v1/binance-futures/incremental_book_L2/2020/04/01/BTCUSDT.csv.gz", Assert.Single(server.Requests).Path);
        List<OrderBookDelta> deltas = rows.Cast<OrderBookDelta>().ToList();
        Assert.Equal([BookAction.Add, BookAction.Add, BookAction.Delete, BookAction.Update], deltas.Select(d => d.Action));
        Assert.Equal([OrderSide.Buy, OrderSide.Sell, OrderSide.Buy, OrderSide.Sell], deltas.Select(d => d.Order.Side));
        Assert.Equal([RecordFlags.Snapshot, RecordFlags.Snapshot, RecordFlags.None, RecordFlags.None], deltas.Select(d => d.Flags));
        Assert.Equal([1UL, 2UL, 3UL, 4UL], deltas.Select(d => d.Sequence));
        Assert.Equal(new Quantity(3.75m, 3), deltas[3].Order.Size);
        client.Dispose();
    }

    [Fact]
    public async Task Rows_outside_the_requested_window_are_dropped_and_the_limit_stops_the_read()
    {
        await using LoopbackServer server = new(_ => StubResponse.Binary(Gzip(TradesCsv)));
        (TestTradingRuntime tradingRuntime, TardisDataClient client, _) = Client(server);
        using TestTradingRuntime tradingRuntimeLifetime = tradingRuntime;
        UnixNanos afterFirst = UnixNanos.FromMicroseconds(1_585_699_200_300_000);
        UnixNanos beforeThird = UnixNanos.FromMicroseconds(1_585_699_200_900_000);

        IReadOnlyList<IData> windowed = await client.LoadTradesAsync(_perpId, afterFirst, beforeThird, null, CancellationToken.None).WaitAsync(Wait.Timeout);
        IReadOnlyList<IData> limited = await client.LoadTradesAsync(_perpId, _dayStart, _dayStart.Add(TimeSpan.FromHours(1)), 2, CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Equal(new TradeId("356714549"), Assert.IsType<TradeTick>(Assert.Single(windowed)).TradeId);
        Assert.Equal(["356714548", "356714549"], limited.Cast<TradeTick>().Select(t => t.TradeId.Value));
        client.Dispose();
    }

    [Fact]
    public async Task A_window_spanning_midnight_reads_one_file_per_utc_day_and_a_missing_day_is_skipped()
    {
        await using LoopbackServer server = new(r => r.Path.Contains("/2020/04/02/", StringComparison.Ordinal) ? StubResponse.Error(404, string.Empty) : StubResponse.Binary(Gzip(TradesCsv)));
        (TestTradingRuntime tradingRuntime, TardisDataClient client, _) = Client(server);
        using TestTradingRuntime tradingRuntimeLifetime = tradingRuntime;

        IReadOnlyList<IData> trades = await client.LoadTradesAsync(_perpId, _dayStart, _dayStart.Add(TimeSpan.FromDays(2)), null, CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Equal(
            ["/v1/binance-futures/trades/2020/04/01/BTCUSDT.csv.gz", "/v1/binance-futures/trades/2020/04/02/BTCUSDT.csv.gz", "/v1/binance-futures/trades/2020/04/03/BTCUSDT.csv.gz"],
            server.Requests.Select(r => r.Path));
        Assert.Equal(6, trades.Count); // 3 rows from each of the two days that exist
        client.Dispose();
    }

    [Fact]
    public async Task Downloaded_files_are_kept_in_the_cache_directory_and_reused_without_a_second_download()
    {
        await using LoopbackServer server = new(_ => StubResponse.Binary(Gzip(TradesCsv)));
        (TestTradingRuntime tradingRuntime, TardisDataClient client, _) = Client(server, _cacheDirectory);
        using TestTradingRuntime tradingRuntimeLifetime = tradingRuntime;

        IReadOnlyList<IData> first = await client.LoadTradesAsync(_perpId, _dayStart, _dayStart.Add(TimeSpan.FromHours(1)), null, CancellationToken.None).WaitAsync(Wait.Timeout);
        IReadOnlyList<IData> second = await client.LoadTradesAsync(_perpId, _dayStart, _dayStart.Add(TimeSpan.FromHours(1)), null, CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Single(server.Requests);
        Assert.True(File.Exists(Path.Combine(_cacheDirectory, "binance-futures", "trades", "2020", "04", "01", "BTCUSDT.csv.gz")));
        Assert.Equal(first.Cast<TradeTick>(), second.Cast<TradeTick>());
        client.Dispose();
    }

    [Fact]
    public async Task A_spot_instrument_uses_the_plain_venue_mapping()
    {
        await using LoopbackServer server = new(_ => StubResponse.Binary(Gzip(TradesCsv)));
        (TestTradingRuntime tradingRuntime, TardisDataClient client, _) = Client(server);
        using TestTradingRuntime tradingRuntimeLifetime = tradingRuntime;
        tradingRuntime.TradingRuntime.Cache.AddInstrument(BybitExecRig.Spot());

        await client.LoadTradesAsync(MarketKey.Parse("bx-market:v2/BYBIT/BTCUSDT"), _dayStart, _dayStart.Add(TimeSpan.FromHours(1)), null, CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Equal("/v1/bybit-spot/trades/2020/04/01/BTCUSDT.csv.gz", Assert.Single(server.Requests).Path);
        client.Dispose();
    }

    [Fact]
    public async Task Requests_are_answered_through_the_sink_and_an_unknown_instrument_is_an_error_response()
    {
        await using LoopbackServer server = new(_ => StubResponse.Binary(Gzip(TradesCsv)));
        (TestTradingRuntime tradingRuntime, TardisDataClient client, RecordingDataSink sink) = Client(server);
        using TestTradingRuntime tradingRuntimeLifetime = tradingRuntime;
        RequestTradeTicks known = new(_perpId, _dayStart, _dayStart.Add(TimeSpan.FromHours(1)), null, null, Guid.NewGuid(), TestTradingRuntime.Now);
        RequestTradeTicks unknown = known with { MarketKey = MarketKey.Parse("bx-market:v2/BINANCE/DOGEUSDT-PERP"), CommandId = Guid.NewGuid() };

        await client.RequestAsync(known, CancellationToken.None).WaitAsync(Wait.Timeout);
        await client.RequestAsync(unknown, CancellationToken.None).WaitAsync(Wait.Timeout);

        DataResponse ok = await sink.NextResponseAsync();
        DataResponse failed = await sink.NextResponseAsync();
        Assert.Equal(known.CommandId, ok.CorrelationId);
        Assert.Equal(typeof(TradeTick), ok.DataType);
        Assert.Equal(3, ok.Data.Count);
        Assert.True(failed.IsError);
        Assert.Contains("bx-market:v2/BINANCE/DOGEUSDT-PERP", failed.Error);
        client.Dispose();
    }

    [Fact]
    public async Task Live_subscriptions_are_refused_because_tardis_is_historical_only()
    {
        await using LoopbackServer server = new();
        (TestTradingRuntime tradingRuntime, TardisDataClient client, RecordingDataSink sink) = Client(server);
        using TestTradingRuntime tradingRuntimeLifetime = tradingRuntime;

        await client.SubscribeAsync(Commands.Trades(_perpId), CancellationToken.None);

        Assert.Contains("historical", Assert.Single(sink.SubscriptionFailures).Reason);
        Assert.Empty(server.Requests);
        client.Dispose();
    }

    [Theory]
    [InlineData("kraken", "BTC/USD", "XBT-USD", "BTC-USD")]
    [InlineData("kraken", "DOGE:USD", "XDG-USD", "DOGE-USD")]
    [InlineData("kraken", "ETH/BTC", "ETH-XBT", "ETH-BTC")]
    [InlineData("hyperliquid", "kPEPE", "KPEPE", "KPEPE")]
    public async Task Dataset_ids_follow_the_venue_and_each_utc_day(string exchange, string raw, string before, string after)
    {
        await using LoopbackServer server = new();
        using TestTradingRuntime runtime = new();
        var instrument = Perpetual(raw);
        runtime.TradingRuntime.Cache.AddInstrument(instrument);
        TardisDataClient client = new(new ClientId("TARDIS"), new TardisDataClientConfig
        {
            ApiKey = "test-key", BaseUrl = server.HttpBase + "/v1",
            ExchangeMap = new Dictionary<string, string> { ["BINANCE:Swap"] = exchange },
        }, runtime.Services);
        try
        {
            var end = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2026, 7, 10, 12, 0, 0, TimeSpan.Zero));
            await client.LoadTradesAsync(instrument.Id, null, end, 3, CancellationToken.None);
            Assert.Equal(new[] { $"/v1/{exchange}/trades/2026/07/09/{before}.csv.gz", $"/v1/{exchange}/trades/2026/07/10/{after}.csv.gz" },
                server.Requests.Select(r => r.Path));
        }
        finally
        {
            client.Dispose();
        }
    }

    [Fact]
    public async Task Optional_ids_and_one_sided_quotes_do_not_drop_a_whole_day()
    {
        string trades = TradesCsv.Replace("356714548", "", StringComparison.Ordinal).Replace("356714549", "", StringComparison.Ordinal);
        string quotes = QuotesCsv + "binance-futures,BTCUSDT,1585699200245000,1585699200355684,,,6409.8,1.25\n";
        await using LoopbackServer server = new(r => StubResponse.Binary(Gzip(r.Path.Contains("/quotes/", StringComparison.Ordinal) ? quotes : trades)));
        var (runtime, client, _) = Client(server);
        using var owner = runtime;
        try
        {
            var end = _dayStart.Add(TimeSpan.FromHours(1));
            var ticks = await client.LoadTradesAsync(_perpId, _dayStart, end, null, CancellationToken.None);
            Assert.Equal(3, ticks.Cast<TradeTick>().Select(t => t.TradeId).Distinct().Count());
            Assert.Single(await client.LoadQuotesAsync(_perpId, _dayStart, end, null, CancellationToken.None));
        }
        finally
        {
            client.Dispose();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Empty_limits_never_fetch_a_day(int limit)
    {
        await using LoopbackServer server = new(_ => StubResponse.Binary(Gzip(TradesCsv)));
        var (runtime, client, _) = Client(server);
        using var owner = runtime;
        try
        {
            Assert.Empty(await client.LoadTradesAsync(_perpId, _dayStart, null, limit, CancellationToken.None));
            Assert.Empty(await client.LoadQuotesAsync(_perpId, _dayStart, null, limit, CancellationToken.None));
            Assert.Empty(await client.LoadBookSnapshotsAsync(_perpId, _dayStart, null, limit, CancellationToken.None));
            Assert.Empty(server.Requests);
        }
        finally
        {
            client.Dispose();
        }
    }

    [Fact]
    public async Task Issue2972_A_bad_compressed_member_cannot_poison_subsequent_requests()
    {
        byte[] corrupt = Gzip(TradesCsv);
        corrupt[^8] ^= 0xff; // bad CRC, intact gzip signature
        int fetches = 0;
        await using LoopbackServer server = new(_ => StubResponse.Binary(++fetches == 1 ? corrupt : Gzip(TradesCsv)));
        var (runtime, client, _) = Client(server, _cacheDirectory);
        using var lifetime = runtime;
        try
        {
            Task<IReadOnlyList<IData>> Read() => client.LoadTradesAsync(_perpId, _dayStart, _dayStart.Add(TimeSpan.FromHours(1)), null, default);
            await Assert.ThrowsAsync<InvalidDataException>(Read);
            var repaired = await Read();
            Assert.Equal(3, repaired.Count);
            Assert.Equal(repaired.Cast<TradeTick>(), (await Read()).Cast<TradeTick>());
            Assert.Equal(2, fetches);

            // Files cached by a previous version also need to recover.
            string cached = Assert.Single(Directory.GetFiles(_cacheDirectory, "*.gz", SearchOption.AllDirectories));
            await File.WriteAllBytesAsync(cached, corrupt);
            await Assert.ThrowsAsync<InvalidDataException>(Read);
            Assert.False(File.Exists(cached));
            Assert.Equal(3, (await Read()).Count);
            Assert.Equal(3, fetches);
        }
        finally { client.Dispose(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue3064_Unanchored_requests_return_the_newest_ticks_across_utc_files(bool trades)
    {
        const long midnight = 1585785600000000;
        await using LoopbackServer server = new(request =>
        {
            int[] seconds = request.Path.Contains("/2020/04/01/", StringComparison.Ordinal) ? [-3, -2, -1] : [0, 1];
            string header = (trades ? TradesCsv : QuotesCsv).Split('\n')[0];
            string csv = header + "\n" + string.Join('\n', seconds.Select(i =>
            {
                long us = midnight + i * 1_000_000L;
                string fields = trades ? FormattableString.Invariant($"{i + 10},buy,6400,1") : "1,6401,6400,1";
                return FormattableString.Invariant($"binance-futures,BTCUSDT,{us},{us},{fields}");
            }));
            return StubResponse.Binary(Gzip(csv));
        });
        var (runtime, client, _) = Client(server);
        using var lifetime = runtime;
        try
        {
            UnixNanos end = UnixNanos.FromMicroseconds(midnight);
            Task<IReadOnlyList<IData>> Fetch(UnixNanos? start) => trades
                ? client.LoadTradesAsync(_perpId, start, end, 2, default)
                : client.LoadQuotesAsync(_perpId, start, end, 2, default);
            var latest = await Fetch(null);
            var earliest = await Fetch(_dayStart);
            Assert.Equal([end.Add(TimeSpan.FromSeconds(-1)), end], latest.Select(t => t.EventTime));
            Assert.Equal([end.Add(TimeSpan.FromSeconds(-3)), end.Add(TimeSpan.FromSeconds(-2))], earliest.Select(t => t.EventTime));
            if (trades) { Assert.Equal(["9", "10"], latest.Cast<TradeTick>().Select(t => t.TradeId.Value)); }
        }
        finally { client.Dispose(); }
    }

    [Fact]
    public async Task Issue2921_Depth_identity_increases_across_midnight_and_survives_separate_requests()
    {
        const long midnight = 1585785600000000;
        await using LoopbackServer server = new(request =>
        {
            long first = request.Path.Contains("/2020/04/01/", StringComparison.Ordinal) ? midnight - 1 : midnight;
            // Distinct snapshots can share a timestamp. Their original row order must survive.
            string csv = FormattableString.Invariant($"header\nx,s,{first},{first},37,4,36,3\nx,s,{first},{first},38,4,36,3\n");
            return StubResponse.Binary(Gzip(csv));
        });
        var (runtime, client, _) = Client(server);
        using var lifetime = runtime;
        try
        {
            UnixNanos at = UnixNanos.FromMicroseconds(midnight);
            async Task<ulong[]> Sequences(UnixNanos from, UnixNanos to) =>
                (await client.LoadBookSnapshotsAsync(_perpId, from, to, null, default))
                    .Cast<OrderBookDepth>().Select(snapshot => snapshot.Sequence).ToArray();

            ulong[] both = await Sequences(_dayStart, at);
            Assert.Equal(4, both.Length);
            Assert.True(both[0] < both[1] && both[1] < both[2] && both[2] < both[3]);
            Assert.Equal(both[..2], await Sequences(_dayStart, at.AddNanos(-1)));
            Assert.Equal(both[2..], await Sequences(at, at));
        }
        finally { client.Dispose(); }
    }

    [Theory]
    [InlineData("trades")]
    [InlineData("quotes")]
    [InlineData("book_snapshot_25")]
    public async Task Issue2972_Limited_reads_reuse_the_entire_validated_day(string dataset)
    {
        string fields = dataset switch
        {
            "trades" => "91,buy,36,3",
            "quotes" => "4,37,36,3",
            _ => "37,4,36,3",
        };
        string csv = $"header\nx,s,1585699200510000,1585699200520000,{fields}\nx,s,1585699200610000,1585699200620000,{fields}\n";
        await using LoopbackServer server = new(_ => StubResponse.Binary(Gzip(csv)));
        var (runtime, client, _) = Client(server, _cacheDirectory);
        using var lifetime = runtime;
        try
        {
            UnixNanos end = _dayStart.Add(TimeSpan.FromHours(1));
            Task<IReadOnlyList<IData>> Read(int count) => dataset switch
            {
                "trades" => client.LoadTradesAsync(_perpId, _dayStart, end, count, default),
                "quotes" => client.LoadQuotesAsync(_perpId, _dayStart, end, count, default),
                _ => client.LoadBookSnapshotsAsync(_perpId, _dayStart, end, count, default),
            };

            Assert.Single(await Read(1));
            Assert.Equal(2, (await Read(2)).Count);
            Assert.Single(server.Requests);
        }
        finally { client.Dispose(); }
    }

    [Fact]
    public async Task Issue2972_Limited_read_rejects_bad_crc_beyond_the_first_buffer_and_retries()
    {
        byte[] valid = Gzip(TradesCsv + string.Concat(Enumerable.Repeat(TradesCsv.Split('\n')[1] + "\n", 1024)));
        byte[] corrupt = valid.ToArray();
        corrupt[^8] ^= 0xff;
        int reads = 0;
        await using LoopbackServer server = new(_ => StubResponse.Binary(++reads == 1 ? corrupt : valid));
        var (runtime, client, _) = Client(server, _cacheDirectory);
        using var lifetime = runtime;
        try
        {
            Task<IReadOnlyList<IData>> Read() => client.LoadTradesAsync(_perpId, _dayStart,
                _dayStart.Add(TimeSpan.FromHours(1)), 1, default);

            await Assert.ThrowsAsync<InvalidDataException>(Read);
            Assert.Single(await Read());
            Assert.Single(await Read());
            Assert.Equal(2, reads);
            Assert.Empty(Directory.GetFiles(_cacheDirectory, "*.tmp", SearchOption.AllDirectories));
        }
        finally { client.Dispose(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue3064_Unanchored_limit_uses_event_time_and_preserves_file_order_for_ties(bool trades)
    {
        // Recorded in receipt order. The last arrival is old, and two earlier ticks
        // share the latest exchange timestamp. Distinguish them by price.
        long[] times = [510_000, 610_000, 610_000, 410_000];
        string csv = "header\n" + string.Join('\n', times.Select((offset, index) =>
        {
            long exchange = 1585699200000000 + offset;
            long local = 1585699200700000 + index;
            string fields = trades ? FormattableString.Invariant($"{index + 1},buy,{100 + index},1")
                : FormattableString.Invariant($"1,110,{100 + index},1");
            return FormattableString.Invariant($"x,s,{exchange},{local},{fields}");
        }));
        await using LoopbackServer server = new(request => request.Path.Contains("/2020/04/01/", StringComparison.Ordinal)
            ? StubResponse.Binary(Gzip(csv)) : StubResponse.Error(404, string.Empty));
        var (runtime, client, _) = Client(server);
        using var lifetime = runtime;
        try
        {
            UnixNanos end = _dayStart.Add(TimeSpan.FromSeconds(1));
            async Task<decimal[]> Prices(UnixNanos? start, int? limit)
            {
                var ticks = trades
                    ? await client.LoadTradesAsync(_perpId, start, end, limit, default)
                    : await client.LoadQuotesAsync(_perpId, start, end, limit, default);
                return ticks.Select(t => t is TradeTick trade ? trade.Price.Value : ((QuoteTick)t).Bid.Value).ToArray();
            }

            Assert.Equal([102m], await Prices(null, 1));
            Assert.Equal([101m, 102m], await Prices(null, 2));
            Assert.Equal([100m, 101m, 102m], await Prices(null, 3));
            Assert.Equal([103m, 100m, 101m, 102m], await Prices(null, 4));
            Assert.Equal([100m, 101m], await Prices(_dayStart, 2));
            Assert.Equal([100m, 101m, 102m, 103m], await Prices(null, null));
        }
        finally { client.Dispose(); }
    }
}
