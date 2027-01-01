using System.Text.Json;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;

using Bytex.Core.Adapters;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Hyperliquid;

public sealed partial class HyperliquidRecordedTests
{
    private static readonly MarketKey _btc = HyperliquidVenue.ToMarketKey("BTC");
    private static readonly StrategyId _strategy = new("Probe-001");
    private static readonly string _fixture = "0x" + new string('1', 64);
    private static readonly string _account = "0x" + new string('2', 40);

    private sealed class Fixture : IDisposable
    {
        public TestTradingRuntime Runtime { get; } = new();
        public RecordingDataSink Data { get; } = new();
        public RecordingExecutionSink Events { get; } = new();
        public HyperliquidDataClient Feed { get; }
        public HyperliquidExecutionClient Exec { get; }
        public OrderFactory Orders { get; }
        public List<JsonElement> Writes { get; } = [];
        public Func<JsonElement, string> Read { get; set; } = _ => "[]";
        public Func<JsonElement, string> Write { get; set; } = _ => HyperliquidPayloads.ExchangeOrderAccepted;
        public Func<string, Task> Market { get; }
        public Func<string, Task> Account { get; }

        public Fixture()
        {
            Feed = new(new ClientId("DATA"), new HyperliquidDataClientConfig
            {
                PrivateKey = _fixture, AccountAddress = _account, BaseUrlHttp = OfflineVenue.Origin, Testnet = true,
            }, Runtime.Services);
            Exec = new(new ClientId("SIM"), new HyperliquidExecutionClientConfig
            {
                PrivateKey = _fixture, AccountAddress = _account, BaseUrlHttp = OfflineVenue.Origin, Testnet = true,
                Leverage = 3m, CrossMargin = true,
            }, Runtime.Services);
            Feed.AttachSink(Data);
            Exec.AttachSink(Events);
            foreach (object client in new object[] { Feed, Exec })
            {
                var http = OfflineVenue.Read<HyperliquidHttp>(client, "_http");
                OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(http, "_http")).Respond = (request, body) =>
                {
                    var json = JsonSerializer.Deserialize<JsonElement>(body);
                    if (json.TryGetProperty("action", out var action))
                    {
                        Writes.Add(action);
                        return Write(action);
                    }
                    return json.GetProperty("type").GetString() == "meta"
                        ? """{"universe":[{"name":"BTC","szDecimals":5,"maxLeverage":40,"onlyIsolated":true}]}"""
                        : Read(json);
                };
            }

            Orders = new OrderFactory(Runtime.Services.ModuleHostId, _strategy, Runtime.Clock);
            Market = OfflineVenue.Delegate<Func<string, Task>>(Feed, "HandleMessageAsync");
            Account = OfflineVenue.Delegate<Func<string, Task>>(Exec, "HandleMessageAsync");
        }

        public async Task<LimitOrder> OrderAsync(TimeInForce tif = TimeInForce.Gtc, bool accepted = false, bool closed = false)
        {
            await Exec.Instruments.LoadAllAsync(CancellationToken.None);
            var order = Orders.Limit(_btc, OrderSide.Buy, new Quantity(.1m, 5), new Price(83000m, 1), timeInForce: tif);
            if (accepted)
            {
                var now = TestTradingRuntime.Now;
                order.Apply(new OrderSubmitted(order.ModuleHostId, _strategy, _btc, order.ClientOrderId,
                    Exec.AccountId, Guid.NewGuid(), now, now));
                order.Apply(new OrderAccepted(order.ModuleHostId, _strategy, _btc, order.ClientOrderId,
                    new VenueOrderId("101"), Exec.AccountId, Guid.NewGuid(), now, now));
                if (closed)
                {
                    order.Apply(new OrderCanceled(order.ModuleHostId, _strategy, _btc, order.ClientOrderId,
                        order.VenueOrderId, Exec.AccountId, Guid.NewGuid(), now, now));
                }
            }
            Runtime.TradingRuntime.Cache.AddOrder(order);
            return order;
        }

        public void Dispose()
        {
            Feed.Dispose();
            Exec.Dispose();
            Runtime.Dispose();
        }
    }

    [Fact]
    public void The_effective_tick_rounds_a_price_only_once()
    {
        HyperliquidAsset btc = new() { Coin = "BTC", MaxLeverage = 40, Index = 0, SizeDecimals = 5 };
        Assert.Equal(10499m, btc.RoundPrice(10499.475m));
        Assert.Equal(10499m, btc.RoundPrice(10498.53m));
        Assert.Equal(10000m, btc.RoundPrice(9999.95m));
        Assert.Equal(123456m, btc.RoundPrice(123456m));
        Assert.Equal(.12346m, (btc with { SizeDecimals = 0 }).RoundPrice(.123456m));
    }

    [Fact]
    public async Task Isolated_assets_retain_the_restriction_when_configuring_cross_margin()
    {
        using Fixture f = new();
        await f.Exec.Instruments.LoadAllAsync(CancellationToken.None);
        Assert.True(HyperliquidAsset.Of(f.Exec.Instruments.Find(_btc)!).IsolatedOnly);
        await OfflineVenue.Delegate<Func<CancellationToken, Task>>(f.Exec, "ApplyLeverageAsync")(CancellationToken.None);
        Assert.False(Assert.Single(f.Writes).GetProperty("isCross").GetBoolean());
    }

    [Fact]
    public async Task Context_interest_outlives_the_first_unsubscribe()
    {
        using Fixture f = new();
        var now = TestTradingRuntime.Now;
        var active = OfflineVenue.Read<HashSet<string>>(f.Feed, "_subscriptions");
        await f.Feed.SubscribeAsync(Commands.Mark(_btc), CancellationToken.None);
        await f.Feed.SubscribeAsync(new SubscribeFundingRates(_btc, null, Guid.NewGuid(), now), CancellationToken.None);
        await f.Feed.UnsubscribeAsync(new UnsubscribeMarkPrices(_btc, null, Guid.NewGuid(), now), CancellationToken.None);
        Assert.Single(active);
        await f.Feed.UnsubscribeAsync(new UnsubscribeFundingRates(_btc, null, Guid.NewGuid(), now), CancellationToken.None);
        Assert.Empty(active);
    }

    [Fact]
    public async Task A_repeated_snapshot_delivers_only_new_trade_ids_including_simultaneous_executions()
    {
        using Fixture f = new();
        await f.Feed.Instruments.LoadAllAsync(CancellationToken.None);
        await f.Market(HyperliquidPayloads.TradesChannel);
        await f.Market(HyperliquidPayloads.TradesChannel);
        await f.Market(HyperliquidPayloads.TradesChannel.Replace("784469253141982", "784469253141983", StringComparison.Ordinal));
        var trades = f.Data.TakeData().Cast<TradeTick>();
        Assert.Equal(["437413095582311", "784469253141982", "784469253141983"], trades.Select(t => t.TradeId.Value));
    }

    [Fact]
    public async Task A_late_candle_cannot_replace_the_forming_interval()
    {
        using Fixture f = new();
        await f.Feed.Instruments.LoadAllAsync(CancellationToken.None);
        var series = new CandleSeries(_btc, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        await f.Feed.SubscribeAsync(Commands.Bars(series), CancellationToken.None);
        await f.Market(HyperliquidPayloads.CandleChannel);
        await f.Market(HyperliquidPayloads.CandleChannelNext);
        await f.Market(HyperliquidPayloads.CandleChannel);
        await f.Market(HyperliquidPayloads.CandleChannelNext);
        Assert.Single(f.Data.TakeData().OfType<Bar>(), b => !b.IsRevision);
    }

    [Fact]
    public async Task Funding_limits_begin_at_the_requested_start()
    {
        using Fixture f = new();
        f.Read = _ => HyperliquidPayloads.BtcFunding;
        await f.Feed.RequestAsync(Commands.RequestFundingRates(_btc, UnixNanos.FromMilliseconds(1790352000015), null, 1), CancellationToken.None);
        var data = (await f.Data.NextResponseAsync()).Data;
        Assert.Equal(UnixNanos.FromMilliseconds(1790352000015), Assert.Single(data).EventTime);
    }

    private static string Row(string type = "Limit", string tif = "Gtc", string cloid = "") =>
        JsonSerializer.Serialize(new
        {
            oid = 101, coin = "BTC", side = "B", sz = ".1", origSz = ".1", timestamp = 1700000000000L,
            orderType = type, limitPx = "82000", triggerPx = type == "Limit" ? "0" : "80000", tif, cloid,
        });

    [Theory]
    [InlineData("filled", OrderStatus.Filled)]
    [InlineData("triggered", OrderStatus.Triggered)]
    [InlineData("rejected", OrderStatus.Rejected)]
    [InlineData("tickRejected", OrderStatus.Rejected)]
    [InlineData("marginCanceled", OrderStatus.Canceled)]
    public async Task Wrapped_status_reports_the_terminal_outcome(string status, OrderStatus expected)
    {
        using Fixture f = new();
        await f.Exec.Instruments.LoadAllAsync(CancellationToken.None);
        f.Read = _ => $"{{\"order\":{{\"order\":{Row()},\"status\":\"{status}\",\"statusTimestamp\":1700000000010}}}}";
        var report = await f.Exec.GenerateOrderStatusReportAsync(_btc, null, new VenueOrderId("101"), CancellationToken.None);
        Assert.Equal(expected, report!.OrderStatus);
    }

    [Fact]
    public async Task A_restored_closed_order_resolves_both_the_numeric_id_and_original_client_id()
    {
        using Fixture f = new();
        var order = await f.OrderAsync(accepted: true, closed: true);
        string row = Row(cloid: HyperliquidVenue.CloidFor(order.ClientOrderId));
        f.Read = _ => $"{{\"order\":{{\"order\":{row},\"status\":\"canceled\"}}}}";
        var report = await f.Exec.GenerateOrderStatusReportAsync(_btc, order.ClientOrderId, null, CancellationToken.None);
        Assert.Equal(order.ClientOrderId, report?.ClientOrderId);
    }

    [Fact]
    public async Task The_timestamp_of_a_status_change_is_distinct_from_acceptance()
    {
        using Fixture f = new();
        await f.Exec.Instruments.LoadAllAsync(CancellationToken.None);
        f.Read = _ => $"{{\"order\":{{\"order\":{Row()},\"status\":\"canceled\",\"statusTimestamp\":1700000000010}}}}";
        var report = await f.Exec.GenerateOrderStatusReportAsync(_btc, null, new VenueOrderId("101"), CancellationToken.None);
        Assert.Equal(UnixNanos.FromMilliseconds(1700000000010), report!.TsLast);
        Assert.Equal(TestTradingRuntime.Now, report.TsAccepted);
    }

    [Theory]
    [InlineData("Take Profit Market", OrderType.MarketIfTouched)]
    [InlineData("Take Profit Limit", OrderType.LimitIfTouched)]
    public async Task Take_profit_orders_are_distinct_from_stops(string type, OrderType expected)
    {
        using Fixture f = new();
        await f.Exec.Instruments.LoadAllAsync(CancellationToken.None);
        f.Read = _ => $"[{Row(type)}]";
        var report = Assert.Single(await f.Exec.GenerateOrderStatusReportsAsync(_btc, null, null, true, CancellationToken.None));
        Assert.Equal(expected, report.OrderType);
    }

    [Theory]
    [InlineData("Ioc", TimeInForce.Ioc, false)]
    [InlineData("Alo", TimeInForce.Gtc, true)]
    public async Task Explicit_order_policies_survive_reconciliation(string policy, TimeInForce tif, bool postOnly)
    {
        using Fixture f = new();
        await f.Exec.Instruments.LoadAllAsync(CancellationToken.None);
        f.Read = _ => $"[{Row(tif: policy)}]";
        var report = Assert.Single(await f.Exec.GenerateOrderStatusReportsAsync(_btc, null, null, true, CancellationToken.None));
        Assert.Equal(tif, report.TimeInForce);
        Assert.Equal(postOnly, report.PostOnly);
    }

    [Fact]
    public async Task Fill_or_kill_cannot_be_submitted_as_a_resting_order()
    {
        using Fixture f = new();
        var o = await f.OrderAsync(TimeInForce.Fok);
        await f.Exec.SubmitOrderAsync(new SubmitOrder(o.ModuleHostId, _strategy, o, null, null, null,
            Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        Assert.Empty(f.Writes);
        Assert.IsType<OrderRejected>(Assert.Single(f.Events.AllOrderEvents));
    }

    [Theory]
    [InlineData("scheduledCancel", typeof(OrderCanceled))]
    [InlineData("tickRejected", typeof(OrderRejected))]
    [InlineData("badAloPxRejected", typeof(OrderRejected))]
    public async Task Terminal_messages_release_the_order(string status, Type expected)
    {
        using Fixture f = new();
        var o = await f.OrderAsync(accepted: true);
        string row = Row(cloid: HyperliquidVenue.CloidFor(o.ClientOrderId));
        await f.Account($"{{\"channel\":\"orderUpdates\",\"data\":[{{\"order\":{row},\"status\":\"{status}\"}}]}}");
        Assert.IsType(expected, Assert.Single(f.Events.AllOrderEvents));
    }

    private static string Fill(int tid, int oid = 101, long time = 1700000000000L) =>
        JsonSerializer.Serialize(new { coin = "BTC", oid, tid, side = "B", sz = ".01", px = "82000", fee = ".25", time });

    private static string User(string fill) => $"{{\"channel\":\"user\",\"data\":{{\"fills\":[{fill}]}}}}";

    [Fact]
    public async Task An_unrelated_fill_does_not_consume_an_adopted_orders_trade_id()
    {
        using Fixture f = new();
        var o = await f.OrderAsync(accepted: true);
        await f.Account(User(Fill(123, oid: 102)));
        Assert.Empty(f.Events.AllOrderEvents);
        await f.Account(User(Fill(123)));
        await f.Account(User(Fill(123)));
        Assert.Equal(o.ClientOrderId, Assert.IsType<OrderFilled>(Assert.Single(f.Events.AllOrderEvents)).ClientOrderId);
    }

    [Fact]
    public async Task An_adopted_order_update_is_resolved_without_a_client_tag()
    {
        using Fixture f = new();
        var o = await f.OrderAsync(accepted: true);
        await f.Account($"{{\"channel\":\"orderUpdates\",\"data\":[{{\"order\":{Row()},\"status\":\"canceled\"}}]}}");
        Assert.Equal(o.ClientOrderId, Assert.IsType<OrderCanceled>(Assert.Single(f.Events.AllOrderEvents)).ClientOrderId);
    }

    [Fact]
    public async Task A_wallet_event_refreshes_balances()
    {
        using Fixture f = new();
        int reads = 0;
        f.Read = info =>
        {
            if (info.GetProperty("type").GetString() == "clearinghouseState") { reads++; }
            return HyperliquidPayloads.ClearinghouseState;
        };
        await f.Account(User(""));
        Assert.Equal(1, reads);
        Assert.Equal(38252.7m, Assert.Single((await f.Events.NextAccountStateAsync()).Balances).Total.Amount);
    }

    private static async Task<HyperliquidHttp> ReadNineFullPages(Fixture f)
    {
        var http = OfflineVenue.Read<HyperliquidHttp>(f.Exec, "_http");
        string page = "[" + string.Join(',', Enumerable.Repeat("{}", 2000)) + "]";
        f.Read = request => request.GetProperty("type").GetString() == "userFills" ? page : "[]";
        for (int i = 0; i < 9; i++) { await http.InfoAsync("userFills"); }
        Assert.Equal(1080, OfflineVenue.Read<int>(http, "_usedWeight"));
        return http;
    }

    [Fact]
    public async Task A_short_page_releases_reserved_weight_to_an_already_waiting_read()
    {
        using Fixture f = new();
        var http = await ReadNineFullPages(f);
        Task<JsonElement>? queued = null;
        f.Read = request =>
        {
            if (request.GetProperty("type").GetString() != "userFills") { return "[]"; }
            Assert.Equal(1200, OfflineVenue.Read<int>(http, "_usedWeight"));
            queued = http.InfoAsync("frontendOpenOrders");
            Assert.False(queued.IsCompleted);
            return "[]";
        };

        await http.InfoAsync("userFills");
        Assert.NotNull(queued);
        await queued.WaitAsync(Wait.Timeout);
        Assert.Equal(1120, OfflineVenue.Read<int>(http, "_usedWeight"));
    }

    [Theory]
    [InlineData("userFills")]
    [InlineData("userFillsByTime")]
    [InlineData("fundingHistory")]
    [InlineData("candleSnapshot")]
    public async Task A_history_request_with_only_its_base_weight_left_can_be_canceled_before_dispatch(string type)
    {
        using Fixture f = new();
        var http = await ReadNineFullPages(f);
        await http.InfoAsync("userRole");
        await http.InfoAsync("frontendOpenOrders");
        await http.InfoAsync("frontendOpenOrders");
        Assert.Equal(1180, OfflineVenue.Read<int>(http, "_usedWeight"));
        int sent = 0;
        var fills = "[" + string.Join(',', Enumerable.Range(1, 40).Select(i => Fill(120000 + i))) + "]";
        f.Read = _ => { sent++; return fills; };

        using CancellationTokenSource caller = new();
        var waiting = http.InfoAsync(type, ct: caller.Token);
        Assert.False(waiting.IsCompleted);
        Assert.Equal(0, sent);
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        Assert.Equal(0, sent);
        Assert.Equal(1180, OfflineVenue.Read<int>(http, "_usedWeight"));
        await http.InfoAsync("frontendOpenOrders").WaitAsync(Wait.Timeout);
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task Rest_budget_counts_the_reconciliation_reads_returned_fills_and_order_batch()
    {
        using Fixture f = new();
        var http = OfflineVenue.Read<HyperliquidHttp>(f.Exec, "_http");
        int Used() => OfflineVenue.Read<int>(http, "_usedWeight");
        await f.Exec.Instruments.LoadAllAsync(default);
        int catalog = Used();

        string fills = "[" + string.Join(',', Enumerable.Range(1, 40)
            .Select(i => Fill(120000 + i, oid: 10000 + i, time: 1700000000000L - i * 1000))) + "]";
        f.Read = request => request.GetProperty("type").GetString() switch
        {
            "frontendOpenOrders" => "[]",
            "userFills" => ReservedFills(),
            "clearinghouseState" => HyperliquidPayloads.ClearinghouseState,
            "orderStatus" => """{"status":"unknownOid"}""",
            _ => throw new InvalidDataException(request.GetRawText()),
        };
        string ReservedFills()
        {
            // The transport must already have room for a full page, even for a short response.
            Assert.Equal(catalog + 20 + 120, Used());
            return fills;
        }
        var recovery = await f.Exec.GenerateMassStatusAsync(null, default);
        Assert.Equal(40, recovery!.FillReports.Count);
        int recovered = Used();
        await f.Exec.GenerateOrderStatusReportAsync(_btc, null, new VenueOrderId("101"), default);
        int checkedOrder = Used();

        var levels = Enumerable.Range(1, 40).Select(i => new HyperliquidOrderWire
        {
            Asset = 0, IsBuy = true, Price = (82000 - i).ToString(System.Globalization.CultureInfo.InvariantCulture),
            Size = "0.001", ReduceOnly = false, TimeInForce = HyperliquidActions.Gtc,
        });
        f.Write = _ => JsonSerializer.Serialize(new
        {
            status = "ok", response = new { type = "order", data = new
            {
                statuses = Enumerable.Range(1, 40).Select(i => new { resting = new { oid = 20000 + i } }),
            } },
        });
        await http.ExchangeAsync(HyperliquidActions.Order(levels), http.NextNonce(), default);

        // Recovery costs 20 for orders, 20 + 2 for fills, 2 for the clearinghouse.
        Assert.Equal((20, 44, 2, 2), (catalog, recovered - catalog, checkedOrder - recovered, Used() - checkedOrder));
    }

    [Fact]
    public async Task Adopted_fills_and_older_open_orders_are_visible_in_reconciliation()
    {
        using Fixture f = new();
        var o = await f.OrderAsync(accepted: true);
        f.Read = _ => $"[{Fill(456)}]";
        var fill = Assert.Single(await f.Exec.GenerateFillReportsAsync(_btc, null, null, null, CancellationToken.None));
        Assert.Equal(o.ClientOrderId, fill.ClientOrderId);
        f.Read = _ => $"[{Row()}]";
        var since = UnixNanos.FromMilliseconds(1700000010000);
        Assert.Single(await f.Exec.GenerateOrderStatusReportsAsync(_btc, since, null, true, CancellationToken.None));
        Assert.Empty(await f.Exec.GenerateOrderStatusReportsAsync(_btc, since, null, false, CancellationToken.None));
    }

    [Fact]
    public async Task Time_bounded_history_overlaps_the_last_millisecond_without_double_counting()
    {
        using Fixture f = new();
        await f.Exec.Instruments.LoadAllAsync(CancellationToken.None);
        const long start = 1700000000000L;
        var page = "[" + string.Join(',', Enumerable.Range(1, 2000).Select(i => Fill(i, time: start + i))) + "]";
        List<JsonElement> calls = [];
        f.Read = info =>
        {
            calls.Add(info);
            return calls.Count == 1 ? page : $"[{Fill(2000, time: start + 2000)},{Fill(2001, time: start + 2000)}]";
        };
        var fills = await f.Exec.GenerateFillReportsAsync(_btc, null, UnixNanos.FromMilliseconds(start),
            UnixNanos.FromMilliseconds(start + 3000), CancellationToken.None);
        Assert.Equal(2001, fills.Select(x => x.TradeId).Distinct().Count());
        Assert.Equal(2001, fills.Count);
        Assert.Equal([start, start + 2000], calls.Select(c => c.GetProperty("startTime").GetInt64()));
        Assert.All(calls, c => Assert.Equal("userFillsByTime", c.GetProperty("type").GetString()));
    }

    private const string Refusal = """{"status":"ok","response":{"type":"cancel","data":{"statuses":[{"error":"venue refusal"}]}}}""";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_refused_cancel_is_pending_then_rejected_even_for_adopted_orders(bool adopted)
    {
        using Fixture f = new();
        var o = await f.OrderAsync(accepted: adopted);
        f.Write = _ => Refusal;
        await f.Exec.CancelOrderAsync(new CancelOrder(o.ModuleHostId, _strategy, _btc, o.ClientOrderId,
            null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        Assert.Collection(f.Events.AllOrderEvents,
            e => Assert.IsType<OrderPendingCancel>(e),
            e => Assert.Contains("venue refusal", Assert.IsType<OrderCancelRejected>(e).Reason, StringComparison.Ordinal));
        var action = Assert.Single(f.Writes);
        Assert.Equal(adopted ? "cancel" : "cancelByCloid", action.GetProperty("type").GetString());
        if (adopted) { Assert.Equal(101, action.GetProperty("cancels")[0].GetProperty("o").GetInt32()); }
    }

    [Theory]
    [InlineData("accepted")]
    [InlineData("status")]
    [InlineData("disconnect")]
    public async Task An_amendment_acknowledges_the_wire_price_or_clears_the_pending_update(string outcome)
    {
        using Fixture f = new();
        var o = await f.OrderAsync(accepted: true);
        if (outcome == "disconnect") { f.Write = _ => throw new IOException("synthetic transport loss"); }
        if (outcome == "status") { f.Write = _ => Refusal; }
        await f.Exec.ModifyOrderAsync(new ModifyOrder(o.ModuleHostId, _strategy, _btc, o.ClientOrderId, o.VenueOrderId,
            null, new Price(82500.4m, 1), null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        Assert.Collection(f.Events.AllOrderEvents,
            e => Assert.IsType<OrderPendingUpdate>(e),
            e =>
            {
                if (outcome == "accepted") { Assert.Equal(82500m, Assert.IsType<OrderUpdated>(e).Price!.Value.Value); }
                else { Assert.IsType<OrderModifyRejected>(e); }
            });
    }
}
