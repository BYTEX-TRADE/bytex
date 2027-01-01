using System.Text.Json;
using Bytex.Adapters.Bybit;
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
using Bytex.Core.Model.Positions;
using Bytex.Core.Adapters;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Bybit;

public sealed partial class BybitRecordedTests
{
    private static readonly StrategyId _strategy = new("Probe-001");
    private static readonly UnixNanos _now = TestTradingRuntime.Now;

    private sealed class Fixture : IDisposable
    {
        public TestTradingRuntime Runtime { get; } = new();
        public RecordingExecutionSink Sink { get; } = new();
        public RecordingDataSink Data { get; } = new();
        public BybitExecutionClient Exec { get; }
        public BybitDataClient Feed { get; }
        public BybitHttp History { get; }
        public Instrument Instrument { get; }
        public MarketKey Key => Instrument.Id;
        public List<(Uri Uri, string Body)> Calls { get; } = [];
        public Func<Uri, string> Reply { get; set; } = _ => BybitPayloads.Envelope("""{"list":[]}""");
        public OrderFactory Orders { get; }
        public Task Account(string body) => OfflineVenue.Delegate<Func<string, Task>>(Exec, "HandleMessageAsync")(body);
        public Task Market(string body) => OfflineVenue.Delegate<Func<string, Task>>(Feed, "HandleMessageAsync")(body);
        public CandleSeries Series(PriceType basis = PriceType.Last, SamplingMethod method = SamplingMethod.Minute) =>
            new(Key, new SamplingRule(1, method, basis), CandleOrigin.Provider);

        public Fixture(BybitProductType type = BybitProductType.Linear, decimal? leverage = null)
        {
            Instrument = type switch
            {
                BybitProductType.Linear => BybitExecRig.Perpetual(),
                BybitProductType.Inverse => BybitExecRig.InversePerpetual(),
                BybitProductType.Option => BybitExecRig.Option(),
                _ => BybitExecRig.Spot(),
            };
            Runtime.TradingRuntime.Cache.AddInstrument(Instrument);
            Orders = new OrderFactory(Runtime.Services.ModuleHostId, _strategy, Runtime.Clock);
            Feed = new BybitDataClient(new ClientId("DATA"), new BybitDataClientConfig
            {
                ProductType = type, ApiKey = "fixture", ApiSecret = "fixture", BaseUrlHttp = OfflineVenue.Origin,
            }, Runtime.Services);
            Exec = new BybitExecutionClient(new ClientId("SIM"), new BybitExecutionClientConfig
            {
                ProductType = type, ApiKey = "fixture", ApiSecret = "fixture", BaseUrlHttp = OfflineVenue.Origin, Leverage = leverage,
            }, Runtime.Services);
            Feed.AttachSink(Data);
            Exec.AttachSink(Sink);
            History = OfflineVenue.Read<BybitHttp>(Feed, "_http");
            foreach (var http in new[] { History, OfflineVenue.Read<BybitHttp>(Exec, "_http") })
            {
                OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(http, "_http")).Respond = (request, body) =>
                {
                    if (request.RequestUri!.AbsolutePath.EndsWith("/time", StringComparison.Ordinal))
                    {
                        return BybitPayloads.Envelope($"{{\"timeNano\":\"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}000000\"}}");
                    }
                    Calls.Add((request.RequestUri, body));
                    return Reply(request.RequestUri);
                };
            }
        }

        public Order Add(bool pending = false)
        {
            var order = Orders.Limit(Key, OrderSide.Buy, Instrument.MakeQuantity(1), Instrument.MakePrice(50000));
            TrackedOrders.Accept(order, Exec.AccountId, "901");
            if (pending)
            {
                order.Apply(new OrderPendingUpdate(order.ModuleHostId, _strategy, Key, order.ClientOrderId,
                    order.VenueOrderId, Exec.AccountId, Guid.NewGuid(), _now, _now));
            }
            Runtime.TradingRuntime.Cache.AddOrder(order);
            return order;
        }

        public void Dispose()
        {
            Exec.Dispose();
            Feed.Dispose();
            Runtime.Dispose();
        }
    }

    private static string Page(object[] list, string cursor = "") =>
        BybitPayloads.Envelope(JsonSerializer.Serialize(new { list, nextPageCursor = cursor }));

    private static string[] BarAt(long open) => [open.ToString(System.Globalization.CultureInfo.InvariantCulture), "100", "110", "90", "101", "1", "101"];

    [Fact]
    public async Task Starting_at_a_close_selects_the_first_requested_candles()
    {
        using Fixture f = new();
        f.Reply = uri =>
        {
            int take = int.Parse(uri.Query.Split('?','&').Single(x => x.StartsWith("limit=", StringComparison.Ordinal))[6..],
                System.Globalization.CultureInfo.InvariantCulture);
            return Page([.. Enumerable.Range(9, 42).Reverse().Take(take).Select(i => BarAt(60000L * i))]);
        };
        var bars = await BybitHistory.FetchBarsAsync(f.History, f.Instrument, f.Series(),
            UnixNanos.FromSeconds(600), UnixNanos.FromSeconds(3000), 5, _now);
        Assert.Equal(Enumerable.Range(10, 5).Select(i => UnixNanos.FromSeconds(i * 60)), bars.Select(b => b.EventTime));
    }

    [Fact]
    public async Task The_incomplete_latest_candle_does_not_consume_a_closed_slot()
    {
        using Fixture f = new();
        f.Reply = _ => f.Calls.Count == 1 ? Page([BarAt(120000), BarAt(60000)]) : Page([BarAt(0)]);
        var bars = await BybitHistory.FetchBarsAsync(f.History, f.Instrument, f.Series(), null, null, 2, UnixNanos.FromSeconds(121));
        Assert.Equal([UnixNanos.FromSeconds(60), UnixNanos.FromSeconds(120)], bars.Select(b => b.EventTime));
    }

    [Theory]
    [InlineData(1, 31)]
    [InlineData(2, 29)]
    public async Task Native_months_close_at_the_next_utc_month_boundary(int month, int days)
    {
        using Fixture f = new();
        var open = new DateTimeOffset(2024, month, 1, 0, 0, 0, TimeSpan.Zero);
        var close = UnixNanos.FromDateTimeOffset(open.AddDays(days));
        f.Reply = _ => Page([BarAt(open.ToUnixTimeMilliseconds())]);
        var series = f.Series(method: SamplingMethod.Month);
        var before = await BybitHistory.FetchBarsAsync(f.History, f.Instrument, series, null, null, null,
            new UnixNanos(close.Value - 1));
        Assert.Empty(before);
        var at = await BybitHistory.FetchBarsAsync(f.History, f.Instrument, series, null, null, null, close);
        Assert.Equal(close, Assert.Single(at).EventTime);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Funding_is_trimmed_after_walking_from_the_requested_anchor(bool fromStart)
    {
        using Fixture f = new();
        static object Rate(int i) => new { fundingRateTimestamp = i.ToString(System.Globalization.CultureInfo.InvariantCulture), fundingRate = ".01" };
        f.Reply = _ => f.Calls.Count == 1
            ? Page([.. Enumerable.Range(4, 200).Reverse().Select(Rate)]) : Page([Rate(3), Rate(2), Rate(1)]);
        await f.Feed.RequestAsync(Commands.RequestFundingRates(f.Key, fromStart ? UnixNanos.FromMilliseconds(1) : null,
            UnixNanos.FromMilliseconds(203), 2), CancellationToken.None);
        var rates = (await f.Data.NextResponseAsync()).Data.Cast<FundingRateUpdate>();
        Assert.Equal(fromStart ? new long[] { 1, 2 } : new long[] { 202, 203 }, rates.Select(r => r.EventTime.ToMilliseconds()));
    }

    [Theory]
    [InlineData(PriceType.Bid)]
    [InlineData(PriceType.Ask)]
    [InlineData(PriceType.Mid)]
    [InlineData(PriceType.Mark)]
    public async Task Trade_klines_cannot_substitute_for_another_price_basis(PriceType basis)
    {
        using Fixture f = new();
        await f.Feed.SubscribeAsync(Commands.Bars(f.Series(basis)), CancellationToken.None);
        Assert.Single(f.Data.SubscriptionFailures);
        await Assert.ThrowsAsync<NotSupportedException>(() => BybitHistory.FetchBarsAsync(f.History, f.Instrument,
            f.Series(basis), null, null, null, _now));
        Assert.Empty(f.Calls);
    }

    [Fact]
    public async Task Funding_deltas_retain_the_previously_announced_settlement_time()
    {
        using Fixture f = new();
        await f.Market(BybitPayloads.TickerSnapshot);
        f.Data.TakeData();
        await f.Market("""{"topic":"tickers.BTCUSDT","type":"delta","data":{"symbol":"BTCUSDT","fundingRate":"0.001"}}""");
        Assert.Equal(UnixNanos.FromMilliseconds(1673280000000), Assert.Single(f.Data.TakeData().OfType<FundingRateUpdate>()).NextFundingTime);
    }

    [Fact]
    public async Task Dated_contracts_never_accrue_perpetual_funding()
    {
        using Fixture f = new();
        f.Reply = u => u.AbsolutePath.EndsWith("risk-limit", StringComparison.Ordinal)
            ? BybitPayloads.LinearRiskLimits : BybitPayloads.LinearInstrumentsPage2;
        await f.Feed.Instruments.LoadAllAsync(CancellationToken.None);
        await f.Market("""
            {"topic":"tickers.BTCUSDT-26SEP25","type":"snapshot","data":{"symbol":"BTCUSDT-26SEP25","fundingRate":"","nextFundingTime":"0","markPrice":"50000"}}
            """);
        Assert.IsType<MarkPriceUpdate>(Assert.Single(f.Data.TakeData()));
    }

    [Fact]
    public async Task A_new_book_snapshot_invalidates_the_missing_side_until_it_returns()
    {
        using Fixture f = new();
        await f.Market(BybitPayloads.TopOfBookSnapshot);
        Assert.Single(f.Data.TakeData());
        await f.Market("""{"topic":"orderbook.1.BTCUSDT","type":"snapshot","data":{"s":"BTCUSDT","b":[["100","2"]],"a":[]}}""");
        Assert.Empty(f.Data.TakeData());
        await f.Market("""{"topic":"orderbook.1.BTCUSDT","type":"delta","data":{"s":"BTCUSDT","b":[],"a":[["102","1"]]}}""");
        var quote = Assert.IsType<QuoteTick>(Assert.Single(f.Data.TakeData()));
        Assert.Equal((100m, 102m), (quote.Bid.Value, quote.Ask.Value));
    }

    [Fact]
    public async Task Option_quote_prices_and_sizes_change_independently()
    {
        using Fixture f = new(BybitProductType.Option);
        await f.Market(BybitPayloads.OptionTickerSnapshot);
        f.Data.TakeData();
        await f.Market("""
            {"topic":"tickers.BTC-25JUN27-106000-P-USDT","type":"delta",
             "data":{"symbol":"BTC-25JUN27-106000-P-USDT","bidPrice":"22910","askSize":"9.55"}}
            """);
        var q = Assert.IsType<QuoteTick>(Assert.Single(f.Data.TakeData()));
        Assert.Equal((22910m, 18.55m, 26205m, 9.55m), (q.Bid.Value, q.BidSize.Value, q.Ask.Value, q.AskSize.Value));
    }

    [Fact]
    public async Task Option_premiums_below_the_tier_boundary_keep_hundredths()
    {
        using Fixture f = new(BybitProductType.Option);
        f.Reply = _ => BybitPayloads.OptionInstruments.Replace("BTC", "ETH", StringComparison.Ordinal)
            .Replace("\"minPrice\": \"5\"", "\"minPrice\": \"0.01\"", StringComparison.Ordinal)
            .Replace("\"tickSize\": \"5\"", "\"tickSize\":\"0.1\",\"tickSizeStep\":[{\"min\":\"0\",\"max\":\"5\",\"tickSize\":\"0.01\"},{\"min\":\"5\",\"max\":\"\",\"tickSize\":\"0.1\"}]", StringComparison.Ordinal);
        await f.Feed.Instruments.LoadAllAsync(CancellationToken.None);
        var option = f.Feed.Instruments.Find(BybitVenue.ToMarketKey("ETH-25JUN27-106000-P-USDT", BybitProductType.Option))!;
        Assert.Equal(2.91m, option.MakePrice(2.91m).Value);
        Assert.Equal(.01m, option.MinPrice!.Value.Value);
        f.Runtime.TradingRuntime.Cache.AddInstrument(option);
        var order = f.Orders.Limit(option.Id, OrderSide.Buy, option.MakeQuantity(.1m), new Price(5.01m, 2));
        await f.Exec.SubmitOrderAsync(new SubmitOrder(order.ModuleHostId, _strategy, order, null, null, null, Guid.NewGuid(), _now), CancellationToken.None);
        Assert.IsType<OrderRejected>(Assert.Single(f.Sink.AllOrderEvents));
    }

    [Fact]
    public async Task Standard_inverse_fees_apply_on_the_base_notional()
    {
        using Fixture f = new(BybitProductType.Inverse);
        f.Reply = u => u.AbsolutePath.EndsWith("risk-limit", StringComparison.Ordinal)
            ? BybitPayloads.InverseRiskLimits : BybitPayloads.InverseInstruments;
        await f.Feed.Instruments.LoadAllAsync(CancellationToken.None);
        var instrument = f.Feed.Instruments.Find(f.Key)!;
        Assert.Equal((.0002m, .00055m), (instrument.MakerFee, instrument.TakerFee));
    }

    private static object Open(string id = "901", string status = "New", int direction = 0,
        string triggerBy = "LastPrice", string type = "Limit", string side = "Buy", string link = "client") =>
        new
        {
            category = "linear", symbol = "BTCUSDT", orderId = id, orderLinkId = link, orderStatus = status, orderType = type,
            stopOrderType = direction == 0 ? "" : "Stop", triggerDirection = direction, triggerBy, side, qty = "0.5",
            price = "50001", triggerPrice = "50000", timeInForce = "GTC", createdTime = "1000", updatedTime = "2000",
        };

    private static object Fill(string id, long at = 1700000000000) =>
        new
        {
            category = "linear", symbol = "BTCUSDT", orderId = "901", orderLinkId = "", execId = id,
            execType = "Trade", execPrice = "50000", execQty = "0.1", execFee = "0.03", execTime = at,
            side = "Buy", orderType = "Limit", isMaker = true,
        };

    [Theory]
    [InlineData("New", false)]
    [InlineData("New", true)]
    [InlineData("PartiallyFilled", false)]
    public async Task Order_amendments_use_the_owned_order_and_cached_instrument(string status, bool noLink)
    {
        using Fixture f = new();
        var order = f.Add(pending: true);
        await f.Account(JsonSerializer.Serialize(new
        {
            topic = "order", data = new[] { Open(status: status, link: noLink ? "" : order.ClientOrderId.Value) },
        }));
        var updated = Assert.IsType<OrderUpdated>(Assert.Single(f.Sink.AllOrderEvents));
        Assert.Equal((order.ClientOrderId, .5m, 50001m), (updated.ClientOrderId, updated.Quantity.Value, updated.Price!.Value.Value));
    }

    [Fact]
    public async Task An_execution_seen_before_ownership_can_be_replayed_exactly_once()
    {
        using Fixture f = new();
        string frame = JsonSerializer.Serialize(new { topic = "execution", data = new[] { Fill("early") } });
        await f.Account(frame);
        Assert.Empty(f.Sink.AllOrderEvents);
        f.Add();
        await f.Account(frame);
        await f.Account(frame);
        Assert.IsType<OrderFilled>(Assert.Single(f.Sink.AllOrderEvents));
    }

    [Fact]
    public async Task An_order_lookup_without_identity_never_returns_a_neighbor()
    {
        using Fixture f = new();
        f.Reply = _ => Page([Open()]);
        Assert.Null(await f.Exec.GenerateOrderStatusReportAsync(f.Key, null, null, CancellationToken.None));
        Assert.Empty(f.Calls);
    }

    [Fact]
    public async Task Historical_lookup_uses_the_same_identity_after_the_order_leaves_realtime()
    {
        using Fixture f = new();
        f.Reply = uri => uri.AbsolutePath.EndsWith("history", StringComparison.Ordinal)
            ? Page([Open(status: "Filled")]) : Page([]);
        var report = await f.Exec.GenerateOrderStatusReportAsync(f.Key, new ClientOrderId("client"), null, CancellationToken.None);
        Assert.Equal(OrderStatus.Filled, report?.OrderStatus);
        Assert.Equal(2, f.Calls.Count);
        Assert.All(f.Calls, c => Assert.Contains("orderLinkId=client", c.Uri.Query, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Buy", 2, "Market", "MarkPrice", OrderType.MarketIfTouched, TriggerType.MarkPrice)]
    [InlineData("Sell", 1, "Limit", "IndexPrice", OrderType.LimitIfTouched, TriggerType.IndexPrice)]
    [InlineData("Buy", 1, "Limit", "LastPrice", OrderType.StopLimit, TriggerType.LastPrice)]
    [InlineData("Sell", 2, "Market", "MarkPrice", OrderType.StopMarket, TriggerType.MarkPrice)]
    public async Task Conditional_reports_retain_direction_and_trigger_source(string side, int direction, string type, string source,
        OrderType kind, TriggerType basis)
    {
        using Fixture f = new();
        f.Reply = _ => Page([Open(direction: direction, triggerBy: source, type: type, side: side)]);
        var report = Assert.Single(await f.Exec.GenerateOrderStatusReportsAsync(f.Key, null, null, true, CancellationToken.None));
        Assert.Equal(kind, report.OrderType);
        Assert.Equal(basis, report.TriggerType);
    }

    [Fact]
    public async Task The_order_history_window_is_distinct_from_the_open_order_snapshot()
    {
        using Fixture f = new();
        var start = UnixNanos.FromMilliseconds(1000);
        var end = UnixNanos.FromMilliseconds(2000);
        await f.Exec.GenerateOrderStatusReportsAsync(f.Key, start, end, false, CancellationToken.None);
        await f.Exec.GenerateOrderStatusReportsAsync(f.Key, start, end, true, CancellationToken.None);
        Assert.Contains("startTime=1000", f.Calls[0].Uri.Query, StringComparison.Ordinal);
        Assert.Contains("endTime=2000", f.Calls[0].Uri.Query, StringComparison.Ordinal);
        Assert.DoesNotContain("startTime=", f.Calls[1].Uri.Query, StringComparison.Ordinal);
        Assert.DoesNotContain("endTime=", f.Calls[1].Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wallet_update_includes_the_configured_leverage()
    {
        using Fixture f = new(leverage: 3m);
        await f.Account("""{"topic":"wallet","data":[{"accountType":"UNIFIED","coin":[{"coin":"USDT","walletBalance":"1000"}]}]}""");
        Assert.Equal(3m, (await f.Sink.NextAccountStateAsync()).DefaultLeverage);
    }

    [Fact]
    public async Task A_spot_cancel_all_includes_the_separate_stop_group()
    {
        using Fixture f = new(BybitProductType.Spot);
        var command = new CancelAllOrders(f.Runtime.Services.ModuleHostId, _strategy, f.Key,
            null, null, Guid.NewGuid(), _now);
        await f.Exec.CancelAllOrdersAsync(command, CancellationToken.None);
        Assert.Empty(f.Calls);

        var qty = f.Instrument.MakeQuantity(.5m);
        var ordinary = f.Orders.Limit(f.Key, OrderSide.Buy, qty, f.Instrument.MakePrice(45000));
        var stop = f.Orders.StopMarket(f.Key, OrderSide.Buy, qty, f.Instrument.MakePrice(51000));
        TrackedOrders.Accept(ordinary, f.Exec.AccountId, "101");
        TrackedOrders.Accept(stop, f.Exec.AccountId, "102");
        f.Runtime.TradingRuntime.Cache.AddOrder(ordinary);
        f.Runtime.TradingRuntime.Cache.AddOrder(stop);
        await f.Exec.CancelAllOrdersAsync(new CancelAllOrders(f.Runtime.Services.ModuleHostId, _strategy, f.Key,
            null, null, Guid.NewGuid(), _now), CancellationToken.None);
        Assert.Equal(2, f.Calls.Count);
        Assert.All(f.Calls, call => Assert.Equal("/v5/order/cancel", call.Uri.AbsolutePath));
        var bodies = f.Calls.Select(call => JsonSerializer.Deserialize<JsonElement>(call.Body))
            .ToDictionary(body => body.GetProperty("orderLinkId").GetString()!, StringComparer.Ordinal);
        Assert.False(bodies[ordinary.ClientOrderId.Value].TryGetProperty("orderFilter", out _));
        Assert.Equal("StopOrder", bodies[stop.ClientOrderId.Value].GetProperty("orderFilter").GetString());
    }

    [Fact]
    public async Task A_spot_cancel_addresses_the_stop_order_namespace()
    {
        using Fixture f = new(BybitProductType.Spot);
        var o = f.Orders.StopMarket(f.Key, OrderSide.Buy, f.Instrument.MakeQuantity(.5m), f.Instrument.MakePrice(50000));
        f.Runtime.TradingRuntime.Cache.AddOrder(o);
        await f.Exec.CancelOrderAsync(new CancelOrder(o.ModuleHostId, _strategy, f.Key, o.ClientOrderId,
            null, null, Guid.NewGuid(), _now), CancellationToken.None);
        Assert.Contains("\"orderFilter\":\"StopOrder\"", Assert.Single(f.Calls).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Account_wide_reads_only_use_settlement_coins_of_the_requested_category()
    {
        using Fixture f = new();
        f.Runtime.TradingRuntime.Cache.AddInstrument(BybitExecRig.InversePerpetual());
        f.Runtime.TradingRuntime.Cache.AddInstrument(BybitExecRig.Option());
        await f.Exec.GenerateOrderStatusReportsAsync(null, null, null, true, CancellationToken.None);
        Assert.Contains("settleCoin=USDT", Assert.Single(f.Calls).Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Other_products_cannot_supply_leverage_or_order_metadata()
    {
        using Fixture f = new(leverage: 3);
        var other = BybitExecRig.Spot();
        f.Runtime.TradingRuntime.Cache.AddInstrument(other);
        f.Runtime.TradingRuntime.Cache.AddInstrument(BybitExecRig.InversePerpetual());
        await OfflineVenue.Delegate<Func<CancellationToken, Task>>(f.Exec, "ApplyLeverageAsync")(CancellationToken.None);
        Assert.Single(f.Calls);
        var order = f.Orders.Limit(other.Id, OrderSide.Buy, other.MakeQuantity(.1m), other.MakePrice(50000));
        await f.Exec.SubmitOrderAsync(new SubmitOrder(order.ModuleHostId, _strategy, order, null, null, null,
            Guid.NewGuid(), _now), CancellationToken.None);
        Assert.IsType<OrderRejected>(Assert.Single(f.Sink.AllOrderEvents));
        Assert.Single(f.Calls);
    }

    [Fact]
    public async Task Execution_pages_survive_an_overlapping_cursor()
    {
        using Fixture f = new();
        f.Reply = u => u.Query.Contains("cursor=next", StringComparison.Ordinal)
            ? Page([Fill("b"), Fill("c")]) : Page([Fill("a"), Fill("b")], "next");
        var reports = await f.Exec.GenerateFillReportsAsync(null, null, null, null, CancellationToken.None);
        Assert.Equal(["a", "b", "c"], reports.Select(x => x.TradeId.Value));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Execution_queries_split_long_windows_and_keep_both_inclusive_edges(bool explicitEnd)
    {
        using Fixture f = new();
        const long end = 1700000000000;
        const long first = end - 8 * 86400000L;
        const long boundary = first + 7 * 86400000L;
        f.Reply = _ => f.Calls.Count == 1 ? Page([Fill("a", first)]) : Page([Fill("b", end)]);
        var reports = await f.Exec.GenerateFillReportsAsync(f.Key, null, UnixNanos.FromMilliseconds(first),
            explicitEnd ? _now : null, CancellationToken.None);
        Assert.Equal(2, reports.Count);
        Assert.Contains($"endTime={boundary - 1}", f.Calls[0].Uri.Query, StringComparison.Ordinal);
        Assert.Contains($"startTime={boundary}", f.Calls[1].Uri.Query, StringComparison.Ordinal);
        Assert.Contains($"endTime={end}", f.Calls[1].Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Positions_include_every_cursor_page()
    {
        using Fixture f = new();
        f.Reply = u => u.Query.Contains("cursor=next", StringComparison.Ordinal)
            ? Page([new { symbol = "BTCUSDT", size = ".3", side = "Sell" }])
            : Page([new { symbol = "BTCUSDT", size = ".2", side = "Buy" }], "next");
        var reports = await f.Exec.GeneratePositionStatusReportsAsync(null, null, null, CancellationToken.None);
        Assert.Equal([PositionSide.Long, PositionSide.Short], reports.Select(r => r.PositionSide));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_explicit_flat_response_can_close_a_position_omitted_from_the_settlement_listing(bool direct)
    {
        using Fixture f = new();
        var o = f.Add();
        var fill = new OrderFilled(o.ModuleHostId, _strategy, f.Key, o.ClientOrderId, o.VenueOrderId, f.Exec.AccountId,
            new TradeId("trade"), new PositionId("position"), o.Side, o.Type, o.Quantity, o.Price!.Value,
            Currencies.USDT, new Money(0, Currencies.USDT), LiquiditySide.Taker, Guid.NewGuid(), _now, _now);
        f.Runtime.TradingRuntime.Cache.AddPosition(new Position(f.Instrument, fill));
        f.Reply = u => u.Query.Contains("symbol=BTCUSDT", StringComparison.Ordinal)
            ? Page([new { symbol = "BTCUSDT", size = "0", side = "" }]) : Page([]);
        var reports = await f.Exec.GeneratePositionStatusReportsAsync(direct ? f.Key : null, null, null, CancellationToken.None);
        Assert.Equal(PositionSide.Flat, Assert.Single(reports).PositionSide);
        Assert.Equal(direct ? 1 : 2, f.Calls.Count);
    }

    [Fact]
    public async Task An_open_funding_window_ends_at_the_measured_venue_clock()
    {
        using Fixture f = new();
        VenueClock clock = OfflineVenue.Read<VenueClock>(f.History, "_clock");
        await clock.MeasureAsync(_ => Task.FromResult(DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeMilliseconds()), CancellationToken.None);
        long before = clock.NowMs();
        Assert.Empty(await BybitHistory.FetchFundingRatesAsync(f.History, f.Key, DateTimeOffset.UnixEpoch));
        long after = clock.NowMs();
        string end = Assert.Single(f.Calls).Uri.Query.Split('?', '&')
            .Single(pair => pair.StartsWith("endTime=", StringComparison.Ordinal))[8..];
        Assert.InRange(long.Parse(end, System.Globalization.CultureInfo.InvariantCulture), before, after);
    }

    private static string OrderFrame(string linkId, string status, string qty = "1.000", string price = "50000.0", string triggerPrice = "") => $$"""
        {"topic":"order","creationTime":1672364262474,"data":[{"symbol":"BTCUSDT","orderId":"901","side":"Buy","orderType":"Limit","price":"{{price}}","qty":"{{qty}}","timeInForce":"GTC","orderStatus":"{{status}}","orderLinkId":"{{linkId}}","reduceOnly":false,"updatedTime":"1672364262457","triggerPrice":"{{triggerPrice}}","category":"linear"}]}
        """;

    [Theory]
    [InlineData("PartiallyFilled", "0.800", "49500.0")]
    [InlineData("New", "1.200", "49500.0")]
    public async Task Order_update_emits_OrderUpdated_when_fields_change_outside_PendingUpdate(string status, string qty, string price)
    {
        using Fixture f = new();
        var order = f.Add(pending: status == "PartiallyFilled");
        if (status == "PartiallyFilled")
        {
            // A partial fill arriving on execution before the order topic confirmation transitions PendingUpdate -> PartiallyFilled.
            order.Apply(new OrderFilled(order.ModuleHostId, _strategy, f.Key, order.ClientOrderId, order.VenueOrderId, f.Exec.AccountId,
                new TradeId("fill-1"), null, order.Side, order.Type, f.Instrument.MakeQuantity(0.2m), f.Instrument.MakePrice(50000m),
                Currencies.USDT, new Money(0m, Currencies.USDT), LiquiditySide.Maker, Guid.NewGuid(), _now, _now));
            Assert.Equal(OrderStatus.PartiallyFilled, order.Status);
        }

        await f.Account(OrderFrame(order.ClientOrderId.Value, status, qty: qty, price: price));

        OrderUpdated updated = Assert.IsType<OrderUpdated>(Assert.Single(f.Sink.AllOrderEvents));
        Assert.Equal(decimal.Parse(qty, System.Globalization.CultureInfo.InvariantCulture), updated.Quantity.Value);
        Assert.Equal(decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture), updated.Price!.Value.Value);
        order.Apply(updated);
        Assert.Equal(updated.Quantity, order.Quantity);
        Assert.Equal(updated.Price, order.Price);
    }

    [Fact]
    public async Task Pending_update_preserves_existing_quantity_price_and_trigger_price_when_omitted_or_zero()
    {
        using Fixture f = new();
        StopLimitOrder order = f.Orders.StopLimit(f.Key, OrderSide.Buy, f.Instrument.MakeQuantity(1m), f.Instrument.MakePrice(50000m), f.Instrument.MakePrice(49000m));
        TrackedOrders.Accept(order, f.Exec.AccountId, "901");
        order.Apply(new OrderFilled(order.ModuleHostId, _strategy, f.Key, order.ClientOrderId, order.VenueOrderId, f.Exec.AccountId,
            new TradeId("fill-1"), null, order.Side, order.Type, f.Instrument.MakeQuantity(0.4m), f.Instrument.MakePrice(50000m),
            Currencies.USDT, new Money(0m, Currencies.USDT), LiquiditySide.Maker, Guid.NewGuid(), _now, _now));
        order.Apply(new OrderPendingUpdate(order.ModuleHostId, _strategy, f.Key, order.ClientOrderId,
            order.VenueOrderId, f.Exec.AccountId, Guid.NewGuid(), _now, _now));
        f.Runtime.TradingRuntime.Cache.AddOrder(order);

        await f.Account(OrderFrame(order.ClientOrderId.Value, "PartiallyFilled", qty: "", price: "49800.0", triggerPrice: "0"));

        OrderUpdated updated = Assert.IsType<OrderUpdated>(Assert.Single(f.Sink.AllOrderEvents));
        Assert.Equal(1m, updated.Quantity.Value);
        Assert.Equal(49800m, updated.Price!.Value.Value);
        Assert.Equal(49000m, updated.TriggerPrice!.Value.Value);
        order.Apply(updated);
        Assert.Equal(OrderStatus.PartiallyFilled, order.Status);
        Assert.Equal(1m, order.Quantity.Value);
        Assert.Equal(49800m, order.Price!.Value.Value);
        Assert.Equal(49000m, order.TriggerPrice!.Value.Value);
    }

    [Fact]
    public async Task Unchanged_market_and_closed_order_updates_do_not_emit_spurious_OrderUpdated()
    {
        using Fixture f = new();
        var open = f.Add();
        MarketOrder market = f.Orders.Market(f.Key, OrderSide.Buy, f.Instrument.MakeQuantity(1m));
        TrackedOrders.Accept(market, f.Exec.AccountId, "902");
        f.Runtime.TradingRuntime.Cache.AddOrder(market);

        var closed = f.Orders.Limit(f.Key, OrderSide.Buy, f.Instrument.MakeQuantity(1m), f.Instrument.MakePrice(50000m));
        TrackedOrders.Accept(closed, f.Exec.AccountId, "903");
        closed.Apply(new OrderCanceled(closed.ModuleHostId, _strategy, f.Key, closed.ClientOrderId, closed.VenueOrderId,
            f.Exec.AccountId, Guid.NewGuid(), _now, _now));
        f.Runtime.TradingRuntime.Cache.AddOrder(closed);

        await f.Account(OrderFrame(open.ClientOrderId.Value, "New", qty: "1.000", price: "50000.0"));
        await f.Account(OrderFrame(market.ClientOrderId.Value, "PartiallyFilled", qty: "1.000", price: "50123.0"));
        await f.Account(OrderFrame(closed.ClientOrderId.Value, "New", qty: "2.000", price: "49000.0"));

        Assert.Empty(f.Sink.AllOrderEvents);
    }
}
