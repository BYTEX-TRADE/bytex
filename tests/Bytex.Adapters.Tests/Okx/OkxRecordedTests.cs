using System.Text.Json;
using Bytex.Adapters.Okx;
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

namespace Bytex.Adapters.Tests.Okx;

public sealed class OkxRecordedTests
{
    private static readonly MarketKey _btc = OkxVenue.ToMarketKey("BTC-USDT");
    private static readonly MarketKey _swap = OkxVenue.ToMarketKey("BTC-USDT-SWAP");
    private static readonly StrategyId _strategy = new("Probe-001");
    private static readonly UnixNanos _now = TestTradingRuntime.Now;
    private const string Ord = "312269865356374016";
    private const long Ms = 1_700_000_000_000;

    private sealed class Fixture : IDisposable
    {
        public TestTradingRuntime Runtime { get; } = new();
        public RecordingExecutionSink Sink { get; } = new();
        public RecordingDataSink Data { get; } = new();
        public OkxExecutionClient Client { get; }
        public OkxDataClient Feed { get; }
        public List<(Uri Uri, string Body)> Calls { get; } = [];
        public string Catalog { get; set; }
        public Func<Uri, string> Reply { get; set; } = uri => throw new InvalidDataException(uri.AbsolutePath);
        public OrderFactory Orders { get; }
        public Task Account(string frame) => OfflineVenue.Delegate<Func<string, Task>>(Client, "HandleMessageAsync")(frame);
        public Task Market(string frame) => OfflineVenue.Delegate<Func<string, Task>>(Feed, "HandleMessageAsync")(frame);
        public OkxHttp Http => OfflineVenue.Read<OkxHttp>(Feed, "_http");

        public Fixture(OkxInstrumentType type = OkxInstrumentType.Spot, decimal? leverage = null)
        {
            Feed = new OkxDataClient(new ClientId("DATA"), new OkxDataClientConfig
            {
                InstrumentType = type, ApiKey = "fixture", ApiSecret = "fixture", ApiPassphrase = "fixture",
                BaseUrlHttp = OfflineVenue.Origin,
            }, Runtime.Services);
            Client = new OkxExecutionClient(new ClientId("SIM"), new OkxExecutionClientConfig
            {
                InstrumentType = type, ApiKey = "fixture", ApiSecret = "fixture", ApiPassphrase = "fixture",
                BaseUrlHttp = OfflineVenue.Origin, Leverage = leverage,
            }, Runtime.Services);
            Client.AttachSink(Sink);
            Feed.AttachSink(Data);
            Catalog = type switch
            {
                OkxInstrumentType.Futures => OkxPayloads.FuturesInstruments,
                OkxInstrumentType.Swap => OkxPayloads.SwapInstruments,
                _ => OkxPayloads.SpotInstruments,
            };
            foreach (object client in new object[] { Client, Feed })
            {
                var http = OfflineVenue.Read<OkxHttp>(client, "_http");
                OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(http, "_http")).Respond =
                    (request, body) => request.RequestUri!.AbsolutePath switch
                    {
                        "/api/v5/public/instruments" => Catalog,
                        "/api/v5/public/position-tiers" => type == OkxInstrumentType.Swap ? OkxPayloads.SwapTiers : OkxPayloads.FuturesTiers,
                        _ => Answer(request.RequestUri, body),
                    };
            }
            Orders = new OrderFactory(Runtime.Services.ModuleHostId, _strategy, Runtime.Clock, useHyphens: false);
        }

        private string Answer(Uri uri, string body)
        {
            Calls.Add((uri, body));
            return Reply(uri);
        }

        public Order Add(string id = Ord, MarketKey? key = null, ClientOrderId? client = null)
        {
            var order = Orders.Limit(key ?? _btc, OrderSide.Buy, new Quantity(1m, 4), new Price(100m, 1), clientOrderId: client);
            TrackedOrders.Accept(order, Client.AccountId, id);
            Runtime.TradingRuntime.Cache.AddOrder(order);
            return order;
        }

        public Task Amend(Order order) => Client.ModifyOrderAsync(new ModifyOrder(Runtime.Services.ModuleHostId,
            _strategy, _btc, order.ClientOrderId, null, null, new Price(99m, 1), null, null, Guid.NewGuid(), _now), default);
        public Task Cancel(Order order) => Client.CancelOrderAsync(new CancelOrder(Runtime.Services.ModuleHostId,
            _strategy, _btc, order.ClientOrderId, null, null, Guid.NewGuid(), _now), default);

        public void Dispose()
        {
            Client.Dispose();
            Feed.Dispose();
            Runtime.Dispose();
        }
    }

    private static CandleSeries Series(SamplingMethod method, PriceType price = PriceType.Last) =>
        new(_btc, new SamplingRule(1, method, price), CandleOrigin.Provider);

    [Theory]
    [InlineData(SamplingMethod.Hour, 6, "6Hutc")]
    [InlineData(SamplingMethod.Hour, 12, "12Hutc")]
    [InlineData(SamplingMethod.Day, 1, "1Dutc")]
    [InlineData(SamplingMethod.Week, 1, "1Wutc")]
    [InlineData(SamplingMethod.Month, 1, "1Mutc")]
    public void Long_lengths_are_aligned_to_UTC(SamplingMethod method, int step, string expected) =>
        Assert.Equal(expected, OkxVenue.Interval(new SamplingRule(step, method, PriceType.Last)));

    [Theory]
    [InlineData(PriceType.Ask)]
    [InlineData(PriceType.Bid)]
    [InlineData(PriceType.Mid)]
    [InlineData(PriceType.Mark)]
    public async Task Trade_candles_cannot_answer_a_different_price_basis(PriceType price)
    {
        using Fixture f = new();
        await f.Feed.Instruments.LoadAllAsync(default);
        var series = Series(SamplingMethod.Minute, price);
        await f.Feed.SubscribeAsync(Commands.Bars(series), default);
        Assert.Single(f.Data.SubscriptionFailures);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            OkxHistory.FetchBarsAsync(f.Http, f.Feed.Instruments.Find(_btc)!, series, null, null, 2, _now));
        Assert.Empty(f.Calls);
    }

    [Theory]
    [InlineData(1672531200000L, 1675209600000L)]
    [InlineData(1706745600000L, 1709251200000L)]
    public async Task Monthly_rest_and_stream_use_the_next_UTC_open(long open, long close)
    {
        using Fixture f = new();
        await f.Feed.Instruments.LoadAllAsync(default);
        var series = Series(SamplingMethod.Month);
        string rows = JsonSerializer.Serialize(new[] { new[] { open.ToString(), "100", "110", "90", "101", "1", "1", "1", "1" } });
        f.Reply = _ => OkxPayloads.Envelope(rows);
        var end = UnixNanos.FromMilliseconds(close);
        var bars = await OkxHistory.FetchBarsAsync(f.Http, f.Feed.Instruments.Find(_btc)!, series, null, end, 1, end);
        Assert.Equal(end, Assert.Single(bars).EventTime);
        await f.Feed.SubscribeAsync(Commands.Bars(series), default);
        await f.Market($$"""{"arg":{"channel":"candle1Mutc","instId":"BTC-USDT"},"data":{{rows}}}""");
        Assert.Equal(end, Assert.IsType<Bar>(Assert.Single(f.Data.TakeData())).EventTime);
    }

    [Fact]
    public async Task An_anchored_candle_limit_reaches_past_the_newest_page()
    {
        using Fixture f = new();
        await f.Feed.Instruments.LoadAllAsync(default);
        const long first = 1_600_000_000_000;
        f.Reply = _ => f.Calls.Count == 1 ? OkxPayloads.CandlePage(first + 301 * 60000, 300) : OkxPayloads.CandlePage(first + 60000, 2);
        var bars = await OkxHistory.FetchBarsAsync(f.Http, f.Feed.Instruments.Find(_btc)!, Series(SamplingMethod.Minute),
            UnixNanos.FromMilliseconds(first), null, 2, _now);
        Assert.Equal(new[] { first + 60000, first + 120000 }, bars.Select(b => b.EventTime.ToMilliseconds()));
        Assert.Equal(2, f.Calls.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Funding_honors_the_limit_from_the_requested_end(bool start)
    {
        using Fixture f = new(OkxInstrumentType.Swap);
        await f.Feed.Instruments.LoadAllAsync(default);
        f.Reply = _ => OkxPayloads.Envelope(JsonSerializer.Serialize(
            (f.Calls.Count == 1 ? Enumerable.Range(3, 200) : Enumerable.Range(1, 2)).Reverse()
            .Select(i => new { fundingTime = i.ToString(), fundingRate = "0.001" })));
        await f.Feed.RequestAsync(Commands.RequestFundingRates(_swap, start ? UnixNanos.FromMilliseconds(1) : null, _now, 2), default);
        var rates = (await f.Data.NextResponseAsync()).Data.Cast<FundingRateUpdate>();
        Assert.Equal(start ? new long[] { 1, 2 } : [201, 202], rates.Select(x => x.EventTime.ToMilliseconds()));
        Assert.Equal(start ? 2 : 1, f.Calls.Count);
    }

    [Theory]
    [InlineData("TRY")]
    [InlineData("BTC")]
    public async Task A_dollar_order_cap_is_not_a_quote_limit_in_another_currency(string quote)
    {
        using Fixture f = new();
        f.Catalog = f.Catalog.Replace("USDT", quote, StringComparison.Ordinal);
        await f.Feed.Instruments.LoadAllAsync(default);
        Assert.Null(f.Feed.Instruments.Find(OkxVenue.ToMarketKey("ETH-" + quote))!.MaxNotional);
    }

    [Fact]
    public async Task Equal_millisecond_trades_restore_chronological_order()
    {
        using Fixture f = new();
        await f.Feed.Instruments.LoadAllAsync(default);
        f.Reply = _ => OkxPayloads.Envelope(JsonSerializer.Serialize(new[] { "90", "89", "88" }
            .Select(id => new { tradeId = id, px = "100", sz = "1", side = "buy", ts = "1700000000000" })));
        await f.Feed.RequestAsync(Commands.RequestTrades(_btc), default);
        Assert.Equal(new[] { "88", "89", "90" }, (await f.Data.NextResponseAsync()).Data.Cast<TradeTick>().Select(t => t.TradeId.Value));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Each_fresh_book_clears_all_levels_even_for_an_empty_snapshot(bool shallow)
    {
        using Fixture f = new();
        await f.Feed.Instruments.LoadAllAsync(default);
        await f.Feed.SubscribeAsync(Commands.Book(_btc, shallow ? 5 : 0), default);
        await f.Market(shallow ? OkxPayloads.SpotBooks5 : OkxPayloads.SpotBooksSnapshot);
        var snapshot = Assert.IsType<OrderBookDeltas>(Assert.Single(f.Data.TakeData()));
        Assert.Equal(BookAction.Clear, snapshot.Deltas.First().Action);
        Assert.All(snapshot.Deltas.Skip(1), d => Assert.Equal(BookAction.Add, d.Action));
        string channel = shallow ? "books5" : "books";
        await f.Market($$"""{"arg":{"channel":"{{channel}}","instId":"BTC-USDT"},"action":"snapshot","data":[{"asks":[],"bids":[],"seqId":2,"ts":"1700000000000"}]}""");
        Assert.Equal(BookAction.Clear, Assert.Single(Assert.IsType<OrderBookDeltas>(Assert.Single(f.Data.TakeData())).Deltas).Action);
    }

    [Fact]
    public async Task A_broken_predecessor_requires_a_fresh_snapshot_but_a_chained_reset_is_valid()
    {
        using Fixture f = new();
        await f.Feed.Instruments.LoadAllAsync(default);
        await f.Feed.SubscribeAsync(Commands.Book(_btc), default);
        await f.Market(OkxPayloads.SpotBooksSnapshot);
        Assert.Single(f.Data.TakeData());
        await f.Market(OkxPayloads.SpotBooksUpdate.Replace("81625399056", "11", StringComparison.Ordinal));
        await f.Market(OkxPayloads.SpotBooksUpdate);
        Assert.Empty(f.Data.TakeData());
        Assert.Contains("BTC-USDT", OfflineVenue.Read<HashSet<string>>(f.Feed, "_awaitingSnapshot"));
        await f.Market(OkxPayloads.SpotBooksSnapshot);
        await f.Market(OkxPayloads.SpotBooksUpdate.Replace("81625399057", "5", StringComparison.Ordinal));
        Assert.Equal(new ulong[] { 81625399056UL, 5UL }, f.Data.TakeData().Cast<OrderBookDeltas>().Select(b => b.Sequence));
    }

    [Fact]
    public async Task An_index_channel_survives_until_its_last_distinct_contract_leaves()
    {
        using Fixture f = new(OkxInstrumentType.Futures);
        using var doc = JsonDocument.Parse(f.Catalog);
        string row = doc.RootElement.GetProperty("data")[0].GetRawText();
        f.Catalog = OkxPayloads.Envelope("[" + row + "," + row.Replace("261030", "261127", StringComparison.Ordinal) + "]");
        await f.Feed.Instruments.LoadAllAsync(default);
        var a = OkxVenue.ToMarketKey("BTC-USD_UM-261030");
        var b = OkxVenue.ToMarketKey("BTC-USD_UM-261127");
        var topics = OfflineVenue.Read<HashSet<(string, string)>>(f.Feed, "_publicTopics");
        foreach (var id in new[] { a, a, b })
        {
            await f.Feed.SubscribeAsync(new SubscribeIndexPrices(id, null, Guid.NewGuid(), _now), default);
        }
        await f.Feed.UnsubscribeAsync(new UnsubscribeIndexPrices(a, null, Guid.NewGuid(), _now), default);
        Assert.Contains(("index-tickers", "BTC-USD"), topics);
        await f.Market(OkxPayloads.IndexTick.Replace("BTC-USDT", "BTC-USD", StringComparison.Ordinal));
        Assert.Equal(b, Assert.IsType<IndexPriceUpdate>(Assert.Single(f.Data.TakeData())).MarketKey);
        await f.Feed.UnsubscribeAsync(new UnsubscribeIndexPrices(b, null, Guid.NewGuid(), _now), default);
        Assert.Empty(topics);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1")]
    public async Task An_amend_push_has_one_terminal_event_and_no_new_acceptance(string result)
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);
        string frame = OkxPayloads.OrderLive(f.Add().ClientOrderId.Value)
            .Replace("\"amendResult\":\"\"", $"\"amendResult\":\"{result}\"", StringComparison.Ordinal)
            .Replace("\"msg\":\"\"", "\"msg\":\"minimum size\"", StringComparison.Ordinal);
        await f.Account(result == "1" ? frame.Replace("\"live\"", "\"canceled\"", StringComparison.Ordinal) : frame);
        var response = Assert.Single(f.Sink.AllOrderEvents);
        if (result == "0") { Assert.IsType<OrderUpdated>(response); }
        else if (result == "1") { Assert.IsType<OrderCanceled>(response); }
        else { Assert.Equal("minimum size", Assert.IsType<OrderModifyRejected>(response).Reason); }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public async Task Persistent_amendResult_on_fills_and_cancellations_does_not_emit_spurious_amendment_events(string amendResult)
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);

        // Partial fill followed by full fill on an order whose earlier amendResult persists on subsequent pushes.
        var filledOrder = f.Add();
        string partial = OkxPayloads.OrderFilled(filledOrder.ClientOrderId.Value)
            .Replace("\"state\":\"filled\"", "\"state\":\"partially_filled\"", StringComparison.Ordinal)
            .Replace("\"tradeId\":\"90957997\"", "\"tradeId\":\"90957996\"", StringComparison.Ordinal)
            .Replace("\"fillSz\":\"1\"", "\"fillSz\":\"0.4\"", StringComparison.Ordinal)
            .Replace("\"accFillSz\":\"1\"", "\"accFillSz\":\"0.4\"", StringComparison.Ordinal)
            .Replace("\"amendResult\":\"\"", $"\"amendResult\":\"{amendResult}\"", StringComparison.Ordinal);
        string closing = OkxPayloads.OrderFilled(filledOrder.ClientOrderId.Value)
            .Replace("\"fillSz\":\"1\"", "\"fillSz\":\"0.6\"", StringComparison.Ordinal)
            .Replace("\"amendResult\":\"\"", $"\"amendResult\":\"{amendResult}\"", StringComparison.Ordinal);

        await f.Account(partial);
        var partialFill = Assert.IsType<OrderFilled>(Assert.Single(f.Sink.AllOrderEvents));
        filledOrder.Apply(partialFill);
        Assert.Equal(OrderStatus.PartiallyFilled, filledOrder.Status);

        await f.Account(closing);
        Assert.Equal(2, f.Sink.AllOrderEvents.Count);
        var finalFill = Assert.IsType<OrderFilled>(f.Sink.AllOrderEvents.Last());
        filledOrder.Apply(finalFill);
        Assert.Equal(OrderStatus.Filled, filledOrder.Status);

        // Cancellation (canceled and mmp_canceled) carrying persistent amendResult emits only OrderCanceled.
        var canceledOrder = f.Add("312269865356374018");
        string canceled = OkxPayloads.OrderCanceled(canceledOrder.ClientOrderId.Value)
            .Replace(Ord, "312269865356374018", StringComparison.Ordinal)
            .Replace("\"amendResult\":\"\"", $"\"amendResult\":\"{amendResult}\"", StringComparison.Ordinal);
        await f.Account(canceled);
        Assert.Equal(3, f.Sink.AllOrderEvents.Count);
        canceledOrder.Apply(Assert.IsType<OrderCanceled>(f.Sink.AllOrderEvents.Last()));
        Assert.Equal(OrderStatus.Canceled, canceledOrder.Status);

        var mmpOrder = f.Add("312269865356374019");
        string mmp = OkxPayloads.OrderCanceled(mmpOrder.ClientOrderId.Value)
            .Replace(Ord, "312269865356374019", StringComparison.Ordinal)
            .Replace("\"state\":\"canceled\"", "\"state\":\"mmp_canceled\"", StringComparison.Ordinal)
            .Replace("\"amendResult\":\"\"", $"\"amendResult\":\"{amendResult}\"", StringComparison.Ordinal);
        await f.Account(mmp);
        Assert.Equal(4, f.Sink.AllOrderEvents.Count);
        mmpOrder.Apply(Assert.IsType<OrderCanceled>(f.Sink.AllOrderEvents.Last()));
        Assert.Equal(OrderStatus.Canceled, mmpOrder.Status);
    }

    [Fact]
    public async Task Duplicate_live_and_closed_order_stream_pushes_do_not_emit_invalid_transitions()
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);
        var order = f.Add();

        // Already Accepted: replayed live push must not emit a duplicate OrderAccepted.
        await f.Account(OkxPayloads.OrderLive(order.ClientOrderId.Value));
        Assert.Empty(f.Sink.AllOrderEvents);

        // Close via cancel, then replay cancel, mmp_canceled, live, and stale amendResult=0 frames.
        await f.Account(OkxPayloads.OrderCanceled(order.ClientOrderId.Value));
        order.Apply(Assert.IsType<OrderCanceled>(Assert.Single(f.Sink.AllOrderEvents)));
        Assert.Equal(OrderStatus.Canceled, order.Status);

        await f.Account(OkxPayloads.OrderCanceled(order.ClientOrderId.Value));
        await f.Account(OkxPayloads.OrderCanceled(order.ClientOrderId.Value).Replace("\"canceled\"", "\"mmp_canceled\"", StringComparison.Ordinal));
        await f.Account(OkxPayloads.OrderLive(order.ClientOrderId.Value));
        await f.Account(OkxPayloads.OrderLive(order.ClientOrderId.Value).Replace("\"amendResult\":\"\"", "\"amendResult\":\"0\"", StringComparison.Ordinal));
        Assert.Single(f.Sink.AllOrderEvents);
    }

    [Fact]
    public async Task Amending_a_partially_filled_order_still_emits_OrderUpdated_and_preserves_resting_price()
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);
        var order = f.Add();
        order.Apply(new OrderFilled(f.Runtime.Services.ModuleHostId, _strategy, _btc, order.ClientOrderId,
            order.VenueOrderId, f.Client.AccountId, new TradeId("t-pre"), null, OrderSide.Buy, OrderType.Limit,
            new Quantity(0.4m, 4), new Price(100m, 1), Currencies.USDT, Money.Zero(Currencies.USDT), LiquiditySide.Maker,
            Guid.NewGuid(), _now, _now));

        string amend = OkxPayloads.OrderLive(order.ClientOrderId.Value)
            .Replace("\"state\":\"live\"", "\"state\":\"partially_filled\"", StringComparison.Ordinal)
            .Replace("\"sz\":\"1\"", "\"sz\":\"0.8\"", StringComparison.Ordinal)
            .Replace("\"px\":\"100\"", "\"px\":\"0\"", StringComparison.Ordinal)
            .Replace("\"amendResult\":\"\"", "\"amendResult\":\"0\"", StringComparison.Ordinal);

        await f.Account(amend);

        var updated = Assert.IsType<OrderUpdated>(Assert.Single(f.Sink.AllOrderEvents));
        order.Apply(updated);
        Assert.Equal(0.8m, updated.Quantity.Value);
        Assert.Equal(100m, updated.Price!.Value.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Amend_failure_clears_pending_with_the_venue_reason_or_transport_error(bool transport)
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);
        f.Reply = _ => transport ? throw new HttpRequestException("socket lost") :
            """{"code":"1","msg":"All operations failed","data":[{"sCode":"51000","sMsg":"minimum size"}]}""";
        await f.Amend(f.Add());
        Assert.Collection(f.Sink.AllOrderEvents, e => Assert.IsType<OrderPendingUpdate>(e),
            e => Assert.Contains(transport ? "socket lost" : "minimum size", Assert.IsType<OrderModifyRejected>(e).Reason));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Cancellation_emits_pending_then_rejection_on_envelope_row_and_transport_failures(int reason)
    {
        using Fixture f = new();
        f.Reply = _ => reason switch
        {
            0 => OkxPayloads.Error("51000", "too late"),
            1 => OkxPayloads.Envelope("""[{"sCode":"51000","sMsg":"too late"}]"""),
            _ => throw new HttpRequestException("too late"),
        };
        await f.Cancel(f.Add());
        Assert.Collection(f.Sink.AllOrderEvents, e => Assert.IsType<OrderPendingCancel>(e),
            e => Assert.Contains("too late", Assert.IsType<OrderCancelRejected>(e).Reason));
    }

    [Fact]
    public async Task Tracked_venue_id_survives_a_blank_client_id_and_unknown_orders_stay_external()
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);
        var order = f.Add();
        await f.Account(OkxPayloads.OrderFilled("").Replace(Ord, "100", StringComparison.Ordinal));
        Assert.Empty(f.Sink.AllOrderEvents);
        await f.Account(OkxPayloads.OrderFilled(""));
        Assert.Equal(order.ClientOrderId, Assert.IsType<OrderFilled>(Assert.Single(f.Sink.AllOrderEvents)).ClientOrderId);
    }

    [Fact]
    public async Task Adopted_venue_identity_is_used_for_query_amend_and_cancel()
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);
        var order = f.Add(client: new ClientOrderId("O-" + Ord));
        f.Reply = uri => uri.AbsolutePath.EndsWith("/order", StringComparison.Ordinal) ? OkxPayloads.PendingOrders("") : OkxPayloads.Amended("");
        await f.Amend(order);
        await f.Cancel(order);
        Assert.NotNull(await f.Client.GenerateOrderStatusReportAsync(_btc, order.ClientOrderId, null, default));
        Assert.Equal(3, f.Calls.Count);
        foreach (var (_, body) in f.Calls.Take(2))
        {
            using var doc = JsonDocument.Parse(body);
            Assert.Equal(Ord, doc.RootElement.GetProperty("ordId").GetString());
            Assert.False(doc.RootElement.TryGetProperty("clOrdId", out _));
        }
        Assert.Contains("ordId=" + Ord, f.Calls.Last().Uri.Query);
        Assert.DoesNotContain("clOrdId", f.Calls.Last().Uri.Query);
    }

    [Fact]
    public async Task The_same_trade_number_on_two_markets_is_two_executions()
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);
        var a = f.Add();
        var b = f.Add("42", OkxVenue.ToMarketKey("ETH-USDT"));
        foreach (var frame in new[] { OkxPayloads.OrderFilled(a.ClientOrderId.Value),
            OkxPayloads.OrderFilled(b.ClientOrderId.Value).Replace("BTC-", "ETH-", StringComparison.Ordinal).Replace(Ord, "42", StringComparison.Ordinal) })
        {
            await f.Account(frame);
            await f.Account(frame);
        }
        Assert.Equal(new[] { a.MarketKey, b.MarketKey }, f.Sink.AllOrderEvents.Cast<OrderFilled>().Select(x => x.MarketKey));
    }

    [Fact]
    public async Task The_execution_clock_precedes_both_order_update_and_billing_time()
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);
        await f.Account(OkxPayloads.OrderFilled(f.Add().ClientOrderId.Value)
            .Replace("\"fillTime\":\"1700000000500\"", "\"fillTime\":\"1700000000000\"", StringComparison.Ordinal));
        Assert.Equal(_now, Assert.IsType<OrderFilled>(Assert.Single(f.Sink.AllOrderEvents)).EventTime);
        f.Reply = _ => OkxPayloads.Fills("O1").Replace("\"ts\":", "\"fillTime\":\"1700000000000\",\"ts\":", StringComparison.Ordinal);
        Assert.Equal(_now, Assert.Single(await f.Client.GenerateFillReportsAsync(null, null, null, null, default)).EventTime);
    }

    [Theory]
    [InlineData(OkxInstrumentType.Swap)]
    [InlineData(OkxInstrumentType.Futures)]
    public async Task Configured_derivative_leverage_survives_balance_reports(OkxInstrumentType type)
    {
        using Fixture f = new(type, 3m);
        f.Reply = _ => OkxPayloads.AccountBalance;
        await OfflineVenue.Delegate<Func<CancellationToken, Task>>(f.Client, "PublishAccountStateAsync")(default);
        Assert.Equal(3m, (await f.Sink.NextAccountStateAsync()).DefaultLeverage);
    }

    [Fact]
    public async Task Cross_margin_reconciliation_excludes_isolated_legs()
    {
        using Fixture f = new(OkxInstrumentType.Swap);
        await f.Client.Instruments.LoadAllAsync(default);
        f.Reply = _ => OkxPayloads.Positions.Replace("ETH-USDT-SWAP\",\"mgnMode\":\"cross", "ETH-USDT-SWAP\",\"mgnMode\":\"isolated", StringComparison.Ordinal);
        Assert.Equal(_swap, Assert.Single(await f.Client.GeneratePositionStatusReportsAsync(null, null, null, default)).MarketKey);
    }

    [Fact]
    public async Task Leverage_and_lookup_exclude_instruments_from_other_OKX_products()
    {
        using Fixture f = new(OkxInstrumentType.Swap, 3m);
        using Fixture spot = new();
        using Fixture dated = new(OkxInstrumentType.Futures);
        await f.Client.Instruments.LoadAllAsync(default);
        foreach (var other in new[] { spot, dated })
        {
            await other.Client.Instruments.LoadAllAsync(default);
            foreach (var instrument in other.Client.Instruments.GetAll())
            {
                f.Runtime.TradingRuntime.Cache.AddInstrument(instrument);
            }
        }
        f.Reply = _ => OkxPayloads.Envelope("[]");
        await OfflineVenue.Delegate<Func<CancellationToken, Task>>(f.Client, "ApplyLeverageAsync")(default);
        Assert.NotEmpty(f.Calls);
        Assert.All(f.Calls, r => Assert.Contains("-SWAP", r.Body));
        Assert.Null(OfflineVenue.Delegate<Func<MarketKey, Instrument?>>(f.Client, "Find")(_btc));
    }

    private static string Page(bool fills, int first, int count) =>
        OkxPayloads.Envelope(JsonSerializer.Serialize(Enumerable.Range(first, count).Select(i => new
        {
            instId = "BTC-USDT", ordId = (9000 - i).ToString(), clOrdId = "C" + i,
            tradeId = (7000 - i).ToString(), billId = (8000 - i).ToString(), side = "buy", state = fills ? "filled" : "live",
            ordType = "limit", fillSz = "1", fillPx = "100", fee = "-0.08", px = "100", sz = "1",
            ts = Ms.ToString(), cTime = Ms.ToString(), uTime = Ms.ToString(),
        })));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Orders_walk_the_order_cursor_preserving_market_and_time_filters(bool pending)
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);
        f.Reply = uri => uri.Query.Contains("after=8901", StringComparison.Ordinal) ? Page(false, 99, 2) : Page(false, 0, 100);
        var orders = await f.Client.GenerateOrderStatusReportsAsync(_btc, _now, _now, pending, default);
        Assert.Equal(101, orders.Count);
        Assert.Equal(101, orders.Select(r => r.VenueOrderId).Distinct().Count());
        Assert.Equal(2, f.Calls.Count);
        Assert.All(f.Calls, r =>
        {
            Assert.Contains("instId=BTC-USDT", r.Uri.Query);
            Assert.Equal(!pending, r.Uri.Query.Contains("begin=" + Ms, StringComparison.Ordinal));
            Assert.Equal(!pending, r.Uri.Query.Contains("end=" + Ms, StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task Fills_use_the_bill_cursor_and_preserve_every_distinct_execution()
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);
        f.Reply = uri => uri.Query.Contains("after=7901", StringComparison.Ordinal) ? Page(true, 99, 2) : Page(true, 0, 100);
        var fills = await f.Client.GenerateFillReportsAsync(_btc, null, _now, _now, default);
        Assert.Equal(101, fills.Count);
        Assert.Equal(101, fills.Select(r => r.TradeId).Distinct().Count());
        Assert.Equal(2, f.Calls.Count);
        Assert.All(f.Calls, r =>
        {
            Assert.Contains("instId=BTC-USDT", r.Uri.Query);
            Assert.Contains("begin=" + Ms, r.Uri.Query);
            Assert.Contains("end=" + Ms, r.Uri.Query);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_repeated_full_page_is_rejected_instead_of_truncating_the_report(bool fills)
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);
        f.Reply = _ => f.Calls.Count > 2 ? throw new InvalidOperationException("cursor loop") : Page(fills, 0, 100);
        if (fills)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => f.Client.GenerateFillReportsAsync(_btc, null, null, null, default));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => f.Client.GenerateOrderStatusReportsAsync(_btc, null, null, false, default));
        }
        Assert.Equal(2, f.Calls.Count);
    }

    [Fact]
    public async Task Cancel_all_reaches_every_pending_page_in_batches_of_twenty()
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);
        f.Reply = uri => uri.AbsolutePath.EndsWith("cancel-batch-orders", StringComparison.Ordinal)
            ? OkxPayloads.Envelope("[]") : uri.Query.Contains("after=", StringComparison.Ordinal) ? Page(false, 100, 1) : Page(false, 0, 100);
        await f.Client.CancelAllOrdersAsync(new CancelAllOrders(f.Runtime.Services.ModuleHostId, _strategy, _btc,
            null, null, Guid.NewGuid(), _now), default);
        var groups = f.Calls.Where(r => r.Body.Length > 0).Select(r => JsonSerializer.Deserialize<JsonElement[]>(r.Body)!).ToArray();
        Assert.Equal(new[] { 20, 20, 20, 20, 20, 1 }, groups.Select(g => g.Length));
        Assert.Equal(101, groups.SelectMany(g => g).Select(e => e.GetProperty("clOrdId").GetString()).Distinct().Count());
    }

    [Theory]
    [InlineData(true, 4)]
    [InlineData(false, 8)]
    public async Task Older_windows_use_the_archival_endpoint_for_its_full_reach(bool fills, int days)
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);
        string expected = fills ? "/fills-history" : "/orders-history-archive";
        f.Reply = uri => uri.AbsolutePath.EndsWith(expected, StringComparison.Ordinal) ? Page(fills, 0, 2) : Page(fills, 0, 1);
        var from = UnixNanos.FromMilliseconds(Ms - days * 86_400_000L);
        int count = fills ? (await f.Client.GenerateFillReportsAsync(_btc, null, from, _now, default)).Count
            : (await f.Client.GenerateOrderStatusReportsAsync(_btc, from, _now, false, default)).Count;
        Assert.Equal(2, count);
        Assert.Contains("begin=" + from.ToMilliseconds(), Assert.Single(f.Calls).Uri.Query);
    }

    [Fact]
    public async Task Order_refusals_preserve_the_row_code_and_reason_for_a_failed_envelope()
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);
        f.Reply = _ => """{"code":"1","msg":"All operations failed","data":[{"sCode":"51155","sMsg":"minimum size"}]}""";
        var http = OfflineVenue.Read<OkxHttp>(f.Client, "_http");
        var error = await Assert.ThrowsAsync<OkxApiException>(() => http.PostSignedAsync("/api/v5/trade/order", new { }, default));
        Assert.Equal("51155", error.Code);
        Assert.Equal("minimum size", error.Msg);
        var order = f.Orders.Limit(_btc, OrderSide.Buy, new Quantity(1m, 4), new Price(100m, 1));
        await f.Client.SubmitOrderAsync(new SubmitOrder(f.Runtime.Services.ModuleHostId, _strategy,
            order, null, null, null, Guid.NewGuid(), _now), default);
        Assert.Equal("minimum size", Assert.Single(f.Sink.AllOrderEvents.OfType<OrderRejected>()).Reason);
    }
}
