using System.Text.Json;
using Bytex.Adapters.Binance;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;
using Bytex.Core.Model.Data;
using Bytex.Core.Adapters;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Binance;

public sealed partial class BinanceRecordedTests
{
    private static readonly UnixNanos _now = TestTradingRuntime.Now;
    private static readonly StrategyId _strategy = BinanceExecRig.Strategy;
    private const BinanceAccountType Usd = BinanceAccountType.UsdMFutures;
    private const BinanceAccountType Spot = BinanceAccountType.Spot;
    private const BinanceAccountType Coin = BinanceAccountType.CoinMFutures;

    private sealed class Fixture : IDisposable
    {
        public TestTradingRuntime Runtime { get; } = new();
        public RecordingExecutionSink Sink { get; } = new();
        public RecordingDataSink Data { get; } = new();
        public BinanceExecutionClient Client { get; }
        public BinanceDataClient Feed { get; }
        public Instrument Instrument { get; }
        public MarketKey Key => Instrument.Id;
        public List<Uri> Calls { get; } = [];
        public Func<Uri, string> Reply { get; set; } = uri => throw new InvalidDataException(uri.AbsolutePath);
        public OrderFactory Orders { get; }
        public Task Account(string frame) => OfflineVenue.Delegate<Func<string, Task>>(Client, "HandleUserMessageAsync")(frame);
        public Task Market(string frame) => OfflineVenue.Delegate<Func<string, Task>>(Feed, "HandleMessageAsync")(frame);
        public BinanceHttp Http => OfflineVenue.Read<BinanceHttp>(Feed, "_http");

        public Fixture(BinanceAccountType type = Spot, bool aggregate = true, decimal? leverage = null, string? websocket = null)
        {
            Feed = new BinanceDataClient(new ClientId("DATA"), new BinanceDataClientConfig
            {
                AccountType = type, ApiKey = "fixture", ApiSecret = "fixture", UseAggTrades = aggregate,
                BaseUrlHttp = OfflineVenue.Origin,
            }, Runtime.Services);
            Client = new BinanceExecutionClient(new ClientId("SIM"), new BinanceExecutionClientConfig
            {
                AccountType = type, ApiKey = "fixture", ApiSecret = "fixture",
                BaseUrlHttp = OfflineVenue.Origin, BaseUrlWs = websocket, Leverage = leverage,
            }, Runtime.Services);
            Client.AttachSink(Sink);
            Feed.AttachSink(Data);
            Instrument = type switch
            {
                Coin => BinanceExecRig.CoinMPerpetual(),
                Usd => BinanceExecRig.Perpetual(),
                _ => BinanceExecRig.Spot(),
            };
            Runtime.TradingRuntime.Cache.AddInstrument(Instrument);
            foreach (object client in new object[] { Client, Feed })
            {
                var http = OfflineVenue.Read<BinanceHttp>(client, "_http");
                foreach (string field in new[] { "_http", "_placements" })
                {
                    OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(http, field)).Reply = request =>
                    {
                        var uri = request.RequestUri!;
                        if (uri.AbsolutePath.EndsWith("/time", StringComparison.Ordinal)) { return """{"serverTime":1700000000000}"""; }
                        if (uri.AbsolutePath.EndsWith("/leverageBracket", StringComparison.Ordinal)) { return "[]"; }
                        Calls.Add(uri);
                        return Reply(uri);
                    };
                }
            }
            Orders = new OrderFactory(Runtime.Services.ModuleHostId, _strategy, Runtime.Clock);
        }

        public Order Add(TimeInForce tif = TimeInForce.Gtc, bool postOnly = false)
        {
            var order = Orders.Limit(Key, OrderSide.Buy, Instrument.MakeQuantity(1), Instrument.MakePrice(100), tif,
                postOnly: postOnly, clientOrderId: new ClientOrderId("tracked"));
            TrackedOrders.Accept(order, Client.AccountId, "28");
            Runtime.TradingRuntime.Cache.AddOrder(order);
            return order;
        }

        public Task Amend(Order order) => Client.ModifyOrderAsync(new ModifyOrder(Runtime.Services.ModuleHostId,
            _strategy, Key, order.ClientOrderId, order.VenueOrderId, null, Instrument.MakePrice(99), null, null, Guid.NewGuid(), _now), default);

        public async Task<FundingRateUpdate[]> Funding(long? start, int? limit)
        {
            await Feed.RequestAsync(Commands.RequestFundingRates(Key,
                start.HasValue ? UnixNanos.FromMilliseconds(start.Value) : null, null, limit), default);
            return (await Data.NextResponseAsync()).Data.Cast<FundingRateUpdate>().ToArray();
        }

        public void Dispose()
        {
            Client.Dispose();
            Feed.Dispose();
            Runtime.Dispose();
        }
    }

    private static string FundingRows(int first, int count) => JsonSerializer.Serialize(Enumerable.Range(first, count)
        .Select(i => new { symbol = "BTCUSDT", fundingTime = i, fundingRate = "0.001" }));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_the_requested_settlements_are_requested_and_returned(bool anchored)
    {
        using Fixture f = new(Usd);
        f.Reply = _ => FundingRows(1, 5);
        var rates = await f.Funding(anchored ? 1 : null, 2);
        Assert.Contains("limit=2", Assert.Single(f.Calls).Query);
        Assert.Equal(anchored ? new long[] { 1, 2 } : [4, 5], rates.Select(r => r.EventTime.ToMilliseconds()));
    }

    [Fact]
    public async Task Zero_settlements_need_no_transport()
    {
        using Fixture f = new(Usd);
        f.Reply = _ => FundingRows(1, 5);
        Assert.Empty(await f.Funding(1, 0));
        Assert.Empty(f.Calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    public async Task Missing_or_epoch_start_uses_a_positive_cursor_to_obtain_all_history(long? start)
    {
        using Fixture f = new(Usd);
        f.Reply = uri => uri.Query.Contains("startTime=1001", StringComparison.Ordinal) ? FundingRows(1001, 500)
            : uri.Query.Contains("startTime=1", StringComparison.Ordinal) ? FundingRows(1, 1000) : FundingRows(1001, 500);
        var rates = await f.Funding(start, null);
        Assert.Equal(Enumerable.Range(1, 1500).Select(i => (long)i), rates.Select(r => r.EventTime.ToMilliseconds()));
        Assert.Equal(2, f.Calls.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Trade_windows_filter_before_capping_and_round_the_lower_bound_up(bool aggregate)
    {
        using Fixture f = new(Spot, aggregate);
        f.Reply = _ => JsonSerializer.Serialize(Enumerable.Range(1, 4)
            .Select(i => new { id = i, time = i, isBuyerMaker = false, price = "100", qty = "1" }));
        await f.Feed.RequestAsync(Commands.RequestTrades(f.Key, UnixNanos.FromMilliseconds(2).AddNanos(1),
            UnixNanos.FromMilliseconds(3), 1), default);
        var trade = Assert.IsType<TradeTick>(Assert.Single((await f.Data.NextResponseAsync()).Data));
        Assert.Equal(UnixNanos.FromMilliseconds(3), trade.EventTime);
        Assert.Contains(aggregate ? "startTime=3" : "limit=1000", Assert.Single(f.Calls).Query);
        await f.Feed.RequestAsync(Commands.RequestTrades(f.Key, UnixNanos.FromMilliseconds(2).AddNanos(1),
            UnixNanos.FromMilliseconds(2).AddNanos(2), 1), default);
        Assert.Empty((await f.Data.NextResponseAsync()).Data);
        Assert.Single(f.Calls);
    }

    [Theory]
    [InlineData(PriceType.Ask)]
    [InlineData(PriceType.Bid)]
    [InlineData(PriceType.Mid)]
    [InlineData(PriceType.Mark)]
    public async Task Native_klines_are_exclusively_last_price(PriceType type)
    {
        using Fixture f = new();
        CandleSeries series = new(f.Key, new SamplingRule(1, SamplingMethod.Minute, type), CandleOrigin.Provider);
        await f.Feed.SubscribeAsync(Commands.Bars(series), default);
        Assert.Single(f.Data.SubscriptionFailures);
        await Assert.ThrowsAsync<NotSupportedException>(() => BinanceHistory.FetchBarsAsync(f.Http,
            f.Instrument, series, null, null, 1, _now));
        Assert.Empty(f.Calls);
    }

    [Fact]
    public async Task The_unfinished_newest_bar_does_not_consume_the_requested_count()
    {
        using Fixture f = new();
        f.Reply = _ => f.Calls.Count == 1
            ? """[[60000,"100","100","100","100","1",119999],[120000,"100","100","100","100","1",179999]]"""
            : """[[0,"100","100","100","100","1",59999]]""";
        CandleSeries series = new(f.Key, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last), CandleOrigin.Provider);
        var bars = await BinanceHistory.FetchBarsAsync(f.Http, f.Instrument, series, null, null, 2, UnixNanos.FromMilliseconds(150000));
        Assert.Equal(new long[] { 60000, 120000 }, bars.Select(b => b.EventTime.ToMilliseconds()));
        Assert.Contains("endTime=59999", f.Calls[1].Query);
    }

    [Fact]
    public async Task A_window_starting_late_in_January_includes_the_whole_overlapping_month()
    {
        using Fixture f = new();
        f.Reply = uri => uri.Query.Contains("startTime=1672574400000", StringComparison.Ordinal) ? "[]" :
            """[[1672531200000,"100","100","100","100","1",1675209599999]]""";
        CandleSeries series = new(f.Key, new SamplingRule(1, SamplingMethod.Month, PriceType.Last), CandleOrigin.Provider);
        var bars = await BinanceHistory.FetchBarsAsync(f.Http, f.Instrument, series, UnixNanos.FromMilliseconds(1675166400000),
            UnixNanos.FromMilliseconds(1675166400000), 1, _now);
        Assert.Equal(UnixNanos.FromMilliseconds(1675209600000), Assert.Single(bars).EventTime);
        Assert.Contains("startTime=1672488000000", Assert.Single(f.Calls).Query);
    }

    [Fact]
    public async Task Dated_contracts_never_emit_perpetual_funding()
    {
        using Fixture f = new(Usd);
        var instrument = BinanceExecRig.DatedFuture();
        f.Runtime.TradingRuntime.Cache.AddInstrument(instrument);
        await f.Market(BinancePayloads.MarkPriceUpdate.Replace("BTCUSDT", instrument.RawSymbol.Value, StringComparison.Ordinal)
            .Replace("1562306400000", "0", StringComparison.Ordinal));
        var data = f.Data.TakeData();
        Assert.Single(data.OfType<MarkPriceUpdate>());
        Assert.Empty(data.OfType<FundingRateUpdate>());
    }

    [Fact]
    public async Task Tradifi_perpetuals_are_loaded_and_resolved_under_the_perpetual_key()
    {
        using Fixture f = new(Usd);
        f.Reply = _ => BinancePayloads.FuturesExchangeInfo.Replace("PERPETUAL", "TRADIFI_PERPETUAL", StringComparison.Ordinal)
            .Replace("BTCUSDT", "XAUUSDT", StringComparison.Ordinal);
        await f.Feed.Instruments.LoadAllAsync(default);
        var key = BinanceVenue.ToMarketKey("XAUUSDT", Usd);
        Assert.IsType<CryptoPerpetual>(f.Feed.Instruments.Find(key));
        Assert.Equal(key, BinanceVenue.ToMarketKey("XAUUSDT", Usd, "TRADIFI_PERPETUAL"));
    }

    private static string Depth(int id) => BinancePayloads.DepthUpdate
        .Replace("157,\"u\":160", $"{id - 1},\"u\":{id}", StringComparison.Ordinal);

    [Fact]
    public async Task Depth_ignores_every_diff_at_or_below_the_snapshot_or_the_last_applied_id()
    {
        using Fixture f = new();
        f.Reply = _ => BinancePayloads.DepthSnapshot;
        await f.Feed.SubscribeAsync(Commands.Book(f.Key), default);
        foreach (int i in new[] { 160, 1027024, 1027026, 1027026 }) { await f.Market(Depth(i)); }
        Assert.Equal(new ulong[] { 1027024, 1027026 }, f.Data.TakeData().Cast<OrderBookDeltas>().Select(d => d.Sequence));
        await f.Feed.UnsubscribeAsync(new UnsubscribeOrderBookDeltas(f.Key, null, Guid.NewGuid(), _now), default);
        await f.Market(Depth(1027027));
        Assert.Empty(f.Data.TakeData());
    }

    [Fact]
    public async Task Reconnect_restores_depth_from_a_new_snapshot_before_more_diffs()
    {
        using Fixture f = new();
        f.Reply = _ => BinancePayloads.DepthSnapshot.Replace("1027024", f.Calls.Count == 1 ? "100" : "200", StringComparison.Ordinal);
        await f.Feed.SubscribeAsync(Commands.Book(f.Key, 20), default);
        await using var socket = OfflineVenue.Delegate<Func<string, bool, WebSocketClient>>(f.Feed, "CreateSocket")("wss://offline.invalid", false);
        await socket.OnConnected!(true);
        await f.Market(Depth(150));
        await f.Market(Depth(202));
        Assert.Equal(new ulong[] { 100, 200, 202 }, f.Data.TakeData().Cast<OrderBookDeltas>().Select(d => d.Sequence));
        Assert.Equal(2, f.Calls.Count);
        Assert.All(f.Calls, r => Assert.Contains("limit=20", r.Query));
    }

    private static string Event(string type, int venueId, string status = "NEW") =>
        $$"""{"e":"executionReport","c":"tracked","x":"{{type}}","X":"{{status}}","i":{{venueId}},"E":1200}""";

    private static async Task Admit(Fixture f)
    {
        await f.Account("""{"id":0,"status":200,"result":{"subscriptionId":7}}""");
    }

    [Fact]
    public async Task Spot_subscription_envelopes_must_belong_to_the_acknowledged_subscription()
    {
        using Fixture f = new();
        f.Add();
        await Admit(f);
        await f.Account("{\"subscriptionId\":8,\"event\":" + Event("CANCELED", 28) + "}");
        Assert.Empty(f.Sink.AllOrderEvents);
        await f.Account("{\"subscriptionId\":7,\"event\":" + Event("CANCELED", 28) + "}");
        Assert.IsType<OrderCanceled>(Assert.Single(f.Sink.AllOrderEvents));
    }

    [Theory]
    [InlineData(Usd, "/private/ws/test-key")]
    [InlineData(Coin, "/ws/test-key")]
    [InlineData(Spot, "/ws-api/v3")]
    public async Task A_user_stream_uses_the_account_route(BinanceAccountType type, string expected)
    {
        await using BinanceExecRig rig = new(type);
        var session = await rig.ConnectAsync(type == Spot ? """{"balances":[]}""" : "[]", "test-key");
        Assert.Equal(expected, session.Path);
        if (type == Spot) { Assert.Empty(rig.Server.RequestsTo("/api/v3/userDataStream")); }
    }

    [Fact]
    public async Task Stopping_a_self_trade_cancels_the_prevented_leg()
    {
        using Fixture f = new();
        f.Add();
        await Admit(f);
        await f.Account(Event("TRADE_PREVENTION", 28, "EXPIRED_IN_MATCH"));
        Assert.IsType<OrderCanceled>(Assert.Single(f.Sink.AllOrderEvents));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Replacement_changes_venue_id_and_suppresses_only_old_cancellations(bool early)
    {
        using Fixture f = new();
        var order = f.Add();
        await Admit(f);
        f.Reply = _ =>
        {
            if (early) { f.Account(Event("CANCELED", 28)).GetAwaiter().GetResult(); }
            return """{"cancelResult":"SUCCESS","newOrderResult":"SUCCESS","newOrderResponse":{"orderId":29}}""";
        };
        await f.Amend(order);
        if (!early) { await f.Account(Event("CANCELED", 28)); }
        await f.Account(Event("NEW", 29));
        await f.Account(Event("CANCELED", 29));
        Assert.Collection(f.Sink.AllOrderEvents,
            e => Assert.IsType<OrderPendingUpdate>(e),
            e => Assert.Equal(new VenueOrderId("29"), Assert.IsType<OrderUpdated>(e).VenueOrderId),
            e => Assert.Equal(new VenueOrderId("29"), Assert.IsType<OrderCanceled>(e).VenueOrderId));
    }

    [Fact]
    public async Task A_failed_replacement_keeps_the_old_order_cancellable()
    {
        using Fixture f = new();
        var order = f.Add();
        await Admit(f);
        f.Reply = _ => throw new HttpRequestException("refused");
        await f.Amend(order);
        await f.Account(Event("CANCELED", 28));
        Assert.IsType<OrderCanceled>(f.Sink.AllOrderEvents.Last());
    }

    [Theory]
    [InlineData(TimeInForce.Gtc, true, "")]
    [InlineData(TimeInForce.Ioc, false, "IOC")]
    [InlineData(TimeInForce.Fok, false, "FOK")]
    public async Task Spot_replacement_preserves_post_only_and_time_in_force(TimeInForce tif, bool postOnly, string value)
    {
        using Fixture f = new();
        f.Reply = _ => """{"newOrderResponse":{"orderId":29}}""";
        await f.Amend(f.Add(tif, postOnly));
        string query = Assert.Single(f.Calls).Query;
        Assert.Contains(postOnly ? "type=LIMIT_MAKER" : "type=LIMIT&", query);
        if (postOnly) { Assert.DoesNotContain("timeInForce=", query); }
        else { Assert.Contains("timeInForce=" + value, query); }
    }

    private static async Task<OrderStatusReport> Report(Fixture f, string type)
    {
        f.Reply = _ => JsonSerializer.Serialize(new
        {
            symbol = "BTCUSDT", clientOrderId = "tracked", orderId = 28, side = "BUY", status = "NEW", type,
            origQty = "1", executedQty = "0", price = "100", icebergQty = "0.1", priceRate = "1.5", timeInForce = "GTC",
        });
        return (await f.Client.GenerateOrderStatusReportAsync(f.Key, null, new VenueOrderId("28"), default))!;
    }

    [Fact]
    public async Task A_maker_report_preserves_post_only()
    {
        using Fixture f = new();
        Assert.True((await Report(f, "LIMIT_MAKER")).PostOnly);
        Assert.False((await Report(f, "LIMIT")).PostOnly);
    }

    [Fact]
    public async Task A_spot_iceberg_report_preserves_display_quantity()
    {
        using Fixture f = new();
        Assert.Equal(.1m, (await Report(f, "LIMIT")).DisplayQuantity?.Value);
    }

    [Fact]
    public async Task A_trailing_report_recovers_the_callback_in_basis_points()
    {
        using Fixture f = new(Usd);
        var report = await Report(f, "TRAILING_STOP_MARKET");
        Assert.Equal(150m, report.TrailingOffset);
        Assert.Equal(TrailingOffsetType.BasisPoints, report.TrailingOffsetType);
        Assert.Null((await Report(f, "LIMIT")).TrailingOffset);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(2000)]
    public async Task An_unrepresentable_trailing_rate_is_refused_before_sending(int offset)
    {
        using Fixture f = new(Usd);
        f.Reply = _ => """{"orderId":28}""";
        var order = f.Orders.TrailingStopMarket(f.Key, OrderSide.Sell, f.Instrument.MakeQuantity(1), offset, TrailingOffsetType.BasisPoints);
        await f.Client.SubmitOrderAsync(new SubmitOrder(f.Runtime.Services.ModuleHostId, _strategy,
            order, null, null, null, Guid.NewGuid(), _now), default);
        Assert.Empty(f.Calls);
        Assert.Contains("callbackRate", Assert.Single(f.Sink.AllOrderEvents.OfType<OrderRejected>()).Reason);
    }

    [Theory]
    [InlineData("100", "0")]
    [InlineData("0", "120")]
    public async Task Empty_amendment_prices_are_not_monetary_zeroes(string price, string trigger)
    {
        using Fixture f = new(Usd);
        f.Add();
        await f.Account($$$"""{"e":"ORDER_TRADE_UPDATE","E":1000,"o":{"c":"tracked","i":28,"x":"AMENDMENT","X":"NEW","q":"1","p":"{{{price}}}","sp":"{{{trigger}}}"}}""");
        var update = Assert.IsType<OrderUpdated>(Assert.Single(f.Sink.AllOrderEvents));
        Assert.Equal(price == "0" ? null : 100m, update.Price?.Value);
        Assert.Equal(trigger == "0" ? null : 120m, update.TriggerPrice?.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_wallet_event_preserves_confirmed_margin_and_configured_leverage(bool checkLeverage)
    {
        using Fixture f = new(Usd, leverage: 3);
        f.Reply = _ => """[{"asset":"USDT","balance":"1000","availableBalance":"900"}]""";
        await OfflineVenue.Delegate<Func<CancellationToken, Task>>(f.Client, "PublishAccountStateAsync")(default);
        var initial = await f.Sink.NextAccountStateAsync();
        await f.Account("""{"e":"ACCOUNT_UPDATE","E":1000,"a":{"B":[{"a":"USDT","wb":"1020","cw":"1020"}]}}""");
        var update = await f.Sink.NextAccountStateAsync();
        if (checkLeverage)
        {
            Assert.Equal(3m, initial.DefaultLeverage);
            Assert.Equal(3m, update.DefaultLeverage);
        }
        else
        {
            Assert.Equal(920m, Assert.Single(update.Balances).Free.Amount);
            Assert.Equal(100m, Assert.Single(update.Balances).Locked.Amount);
        }
    }

    private static string Fills(int start, int count) => JsonSerializer.Serialize(
        Enumerable.Range(start, count).Select(i => new
        {
            id = i, orderId = i == 1199 ? 29 : 28, isBuyer = true, price = "100", qty = "1", commission = "0.1",
            commissionAsset = "USDT", time = 1000 + i, isMaker = true,
        }));

    [Theory]
    [InlineData(Spot)]
    [InlineData(Usd)]
    public async Task Fill_pagination_advances_by_trade_id_and_reapplies_the_original_filters(BinanceAccountType type)
    {
        using Fixture f = new(type);
        f.Reply = uri => uri.Query.Contains("fromId=1001", StringComparison.Ordinal)
            ? Fills(1000, 201) : Fills(1, uri.Query.Contains("limit=1000", StringComparison.Ordinal) ? 1000 : 500);
        var fills = await f.Client.GenerateFillReportsAsync(f.Key, new VenueOrderId("28"), UnixNanos.FromMilliseconds(1001),
            UnixNanos.FromMilliseconds(2199), default);
        Assert.Equal(1198, fills.Count);
        Assert.Equal("1198", fills.Last().TradeId.Value);
        Assert.Equal(2, f.Calls.Count);
        string page = f.Calls[1].Query;
        Assert.Contains("fromId=1001", page);
        Assert.DoesNotContain("orderId=", page);
        Assert.DoesNotContain("startTime=", page);
        Assert.DoesNotContain("endTime=", page);
    }

    [Theory]
    [InlineData(Spot)]
    [InlineData(Usd)]
    public async Task Mass_reconciliation_includes_cached_orders_or_open_positions_after_the_venue_order_is_gone(BinanceAccountType type)
    {
        using Fixture f = new(type);
        if (type == Spot) { f.Add(); }
        f.Reply = uri => uri.AbsolutePath.Split('/').Last() switch
        {
            "openOrders" or "openAlgoOrders" => "[]",
            "positionRisk" => """[{"symbol":"BTCUSDT","positionAmt":"1","entryPrice":"100"}]""",
            "userTrades" or "myTrades" => Fills(1, 1),
            _ => throw new InvalidDataException(uri.AbsolutePath),
        };
        var snapshot = await f.Client.GenerateMassStatusAsync(null, default);
        Assert.Empty(snapshot!.OrderReports);
        Assert.Equal("1", Assert.Single(snapshot.FillReports).TradeId.Value);
    }

    [Fact]
    public async Task A_coin_margined_query_returns_only_the_requested_contract()
    {
        using Fixture f = new(Coin);
        f.Reply = uri => uri.AbsolutePath.EndsWith("exchangeInfo", StringComparison.Ordinal) ? BinancePayloads.CoinMExchangeInfo :
            """[{"symbol":"BTCUSD_PERP","positionAmt":"2"},{"symbol":"BTCUSD_261225","positionAmt":"1"}]""";
        await OfflineVenue.Read<BinanceInstrumentProvider>(f.Client, "_instruments").LoadAllAsync(default);
        var reports = await f.Client.GeneratePositionStatusReportsAsync(f.Key, null, null, default);
        Assert.Equal(f.Key, Assert.Single(reports).MarketKey);
        Assert.DoesNotContain("symbol=", f.Calls.Last().Query);
    }

    [Theory]
    [InlineData(null, "wss://ws-api.binance.com:443/ws-api/v3")]
    [InlineData(BinanceVenue.SpotWsBase, "wss://ws-api.binance.com:443/ws-api/v3")]
    [InlineData("wss://offline.invalid:12345/proxy/", "wss://offline.invalid:12345/proxy/ws-api/v3")]
    public void The_spot_user_stream_uses_the_declared_origin_or_explicit_override(string? configured, string expected)
    {
        using Fixture f = new(Spot, websocket: configured);
        var uri = OfflineVenue.Delegate<Func<string?, Uri>>(f.Client, "UserStreamUri")(null);
        Assert.Equal(new Uri(expected), uri);
        var spot = Assert.Single(new BinancePlugin().Describe().Families, family => family.Name == "spot");
        if (configured is null or BinanceVenue.SpotWsBase)
        {
            Assert.Equal(new Uri(spot.ExecutionWsBase! + "/ws-api/v3"), uri);
        }
    }

    private static long Parameter(Uri request, string key, long fallback = 0)
    {
        string? value = System.Web.HttpUtility.ParseQueryString(request.Query)[key];
        return value == null ? fallback : long.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    [Theory]
    [InlineData(Spot)]
    [InlineData(Usd)]
    [InlineData(Coin)]
    public async Task Issue3058_Sparse_and_dense_order_history_windows_respect_family_caps(BinanceAccountType type)
    {
        using Fixture f = new(type);
        long width = (type == Spot ? 1L : 7L) * 86_400_000;
        long from = _now.ToMilliseconds() - 3 * width;
        var rows = new[] { from + width - 1, from + width }
            .Concat(Enumerable.Range(1, 1002).Select(i => from + width + i))
            .Concat([from + 2 * width - 1, from + 2 * width, from + 3 * width])
            .Select((time, i) => new
            {
                symbol = BinanceVenue.ToRawSymbol(f.Key), orderId = 100L + i, side = "BUY", status = "NEW", type = "LIMIT", time,
                origQty = "1", executedQty = "0", price = "100", timeInForce = "GTC",
            }).ToArray();
        f.Reply = uri =>
        {
            long start = Parameter(uri, "startTime");
            long end = Parameter(uri, "endTime", long.MaxValue);
            if (uri.AbsolutePath.EndsWith("/allAlgoOrders", StringComparison.Ordinal)) { return "[]"; }
            long cursor = Parameter(uri, "orderId");
            if (start != 0 && end - start >= width) { throw new InvalidDataException("allOrders interval too long"); }
            return JsonSerializer.Serialize(rows.Where(r => r.time >= start && r.time <= end && r.orderId >= cursor)
                .Take((int)Parameter(uri, "limit", 500)));
        };
        var result = await f.Client.GenerateOrderStatusReportsAsync(f.Key, UnixNanos.FromMilliseconds(from), _now, false, default);
        Assert.Equal(rows.Select(r => r.orderId), result.Select(r => long.Parse(r.VenueOrderId.Value, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.True(f.Calls.Count > 3);
        var withEmptyFirst = await f.Client.GenerateOrderStatusReportsAsync(f.Key, UnixNanos.FromMilliseconds(from - width), _now, false, default);
        Assert.Equal(result.Select(r => r.VenueOrderId), withEmptyFirst.Select(r => r.VenueOrderId));
    }

    [Theory]
    [InlineData(Coin, false)]
    [InlineData(Coin, true)]
    [InlineData(Spot, false)]
    public async Task Issue3102_Start_anchored_candles_take_the_first_two_actual_closes_even_on_a_newest_first_venue(
        BinanceAccountType type, bool longRange)
    {
        using Fixture f = new(type);
        long step = longRange ? 86_400_000 : 60_000;
        int closed = longRange ? 401 : 5;
        var series = new CandleSeries(f.Key, new SamplingRule(1, longRange ? SamplingMethod.Day : SamplingMethod.Minute, PriceType.Last));
        var end = UnixNanos.FromMilliseconds((closed + 2) * step);
        var now = end.AddNanos(1);
        f.Reply = uri =>
        {
            long from = Parameter(uri, "startTime");
            long to = Parameter(uri, "endTime");
            if (type == Coin && to - from > 200L * 86_400_000) { throw new InvalidDataException("klines range exceeds 200 days"); }
            int limit = (int)Parameter(uri, "limit");
            var opens = Enumerable.Range(2, closed + 1).Select(i => i * step).Where(t => t >= from && t <= to);
            return JsonSerializer.Serialize((type == Coin ? opens.TakeLast(limit) : opens.Take(limit))
                .Select(t => new object[] { t, "100", "100", "100", "100", "1", t + step - 1 }));
        };
        Task<IReadOnlyList<Bar>> Fetch(int? limit) => BinanceHistory.FetchBarsAsync(f.Http, f.Instrument,
            series, UnixNanos.FromMilliseconds(2 * step), end, limit, now);
        var reference = await Fetch(null);
        Assert.Equal(closed, reference.Count);
        Assert.Equal(end, reference[^1].EventTime);
        Assert.Equal(reference.Take(2).Select(t => t.EventTime), (await Fetch(2)).Select(t => t.EventTime));
    }
}
