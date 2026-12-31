using System.Text.Json;
using Bytex.Adapters.Gate;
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

using Bytex.Core.Adapters;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Gate;

public sealed partial class GateRecordedExecutionTests
{
    private static readonly MarketKey _btc = GateVenue.ToMarketKey("BTC_USDT");
    private static readonly StrategyId _strategy = new("Probe-001");
    private static readonly UnixNanos _time = UnixNanos.FromMilliseconds(1790350000123L);

    private sealed class Fixture : IDisposable
    {
        public Fixture(GateProductType product = GateProductType.Futures)
        {
            GateExecutionClientConfig config = new()
            {
                ProductType = product, ApiKey = "fixture", ApiSecret = "fixture", BaseUrlHttp = OfflineVenue.Origin,
            };
            Client = new GateExecutionClientFactory().Create(new ClientId("GATE"), config, Runtime.Services);
            Client.AttachSink(Sink);
            GateHttp http = OfflineVenue.Read<GateHttp>(Client, "_http");
            var venue = OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(http, "_http"));
            venue.Reply = request =>
            {
                string path = request.RequestUri!.AbsolutePath;
                return path switch
                {
                    "/api/v4/spot/time" => JsonSerializer.Serialize(new { server_time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }),
                    "/api/v4/spot/currency_pairs" => GatePayloads.CurrencyPairs,
                    "/api/v4/futures/usdt/contracts" => GatePayloads.FuturesContracts,
                    _ => Reply(request.RequestUri),
                };
            };
            Orders = new OrderFactory(Runtime.Services.ModuleHostId, _strategy, Runtime.Clock);
        }

        public TestTradingRuntime Runtime { get; } = new();
        public IExecutionClient Client { get; }
        public RecordingExecutionSink Sink { get; } = new();
        public OrderFactory Orders { get; }
        public Func<Uri, string> Reply { get; set; } = _ => "[]";
        public InstrumentProviderBase Instruments => OfflineVenue.Read<InstrumentProviderBase>(Client, "_instruments");
        public void Push(string method, string json) =>
            OfflineVenue.Delegate<Action<JsonElement>>(Client, method)(JsonSerializer.Deserialize<JsonElement>(json));
        public LimitOrder Add(string id, OrderSide side = OrderSide.Buy)
        {
            Instrument instrument = Instruments.Find(_btc)!;
            var order = Orders.Limit(_btc, side, instrument.MakeQuantity(.05m), instrument.MakePrice(83000m),
                clientOrderId: new ClientOrderId(id));
            Runtime.TradingRuntime.Cache.AddOrder(order);
            return order;
        }

        public void Dispose()
        {
            Client.Dispose();
            Runtime.Dispose();
        }
    }

    [Fact]
    public async Task Futures_amendments_update_price_and_size_without_a_second_acceptance()
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        var order = f.Add("O-1");
        var now = TestTradingRuntime.Now;
        order.Apply(new OrderSubmitted(f.Runtime.Services.ModuleHostId, _strategy, _btc, order.ClientOrderId,
            f.Client.AccountId, Guid.NewGuid(), now, now));
        f.Push("HandleOrderChange", GatePayloads.FuturesOrder("t-O-1", 500, left: 500));
        order.Apply(Assert.IsType<OrderAccepted>(Assert.Single(f.Sink.AllOrderEvents)));
        f.Push("HandleOrderChange", GatePayloads.FuturesOrder("t-O-1", 500, left: 500));
        f.Push("HandleOrderChange", GatePayloads.FuturesOrder("t-O-1", 300, "82000", left: 300));
        var amended = Assert.IsType<OrderUpdated>(Assert.Single(f.Sink.AllOrderEvents.Skip(1)));
        Assert.Equal(.03m, amended.Quantity.Value);
        Assert.Equal(82000m, amended.Price!.Value.Value);
    }

    [Fact]
    public async Task A_zero_completion_time_preserves_the_creation_time_and_an_open_order_survives_the_lookback()
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Add("O-1");
        string row = GatePayloads.FuturesOrder("t-O-1", 500, left: 500)[..^1] + ",\"finish_time\":0}";
        f.Push("HandleOrderChange", row);
        Assert.Equal(_time, Assert.IsType<OrderAccepted>(Assert.Single(f.Sink.AllOrderEvents)).EventTime);
        f.Reply = _ => $"[{row}]";
        var report = Assert.Single(await f.Client.GenerateOrderStatusReportsAsync(_btc, _time.AddNanos(1), null, true, CancellationToken.None));
        Assert.Equal(_time, report.TsAccepted);
        Assert.Equal(_time, report.TsLast);
    }

    [Theory]
    [InlineData("liquidated")]
    [InlineData("auto_deleveraged")]
    [InlineData("reduce_out")]
    public async Task Forced_venue_closures_match_the_stream_cancellation(string reason)
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        string row = GatePayloads.FuturesOrder("t-O-1", 500, status: "finished", left: 500, finishAs: reason);
        f.Reply = _ => $"[{row}]";
        Assert.Equal(OrderStatus.Canceled, Assert.Single(await f.Client.GenerateOrderStatusReportsAsync(_btc, null, null, false, CancellationToken.None)).OrderStatus);
    }

    [Theory]
    [InlineData("poc")]
    [InlineData("fok")]
    [InlineData("cancelled")]
    public async Task A_spot_miss_is_a_cancellation_in_the_stream_and_the_report(string reason)
    {
        using Fixture f = new(GateProductType.Spot);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Add("O-1");
        string row = GatePayloads.SpotOrder("t-O-1", "closed", "1", reason);
        f.Push("HandleOrderChange", row[..^1] + ",\"event\":\"finish\"}");
        Assert.IsType<OrderCanceled>(Assert.Single(f.Sink.AllOrderEvents));
        f.Reply = _ => $"[{row}]";
        Assert.Equal(OrderStatus.Canceled, Assert.Single(await f.Client.GenerateOrderStatusReportsAsync(_btc, null, null, false, CancellationToken.None)).OrderStatus);
    }

    [Fact]
    public async Task Spot_open_orders_precede_the_window_but_remain_in_the_snapshot()
    {
        using Fixture f = new(GateProductType.Spot);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Reply = _ => $"[{GatePayloads.SpotOrder("t-O-1")}]";
        Assert.Single(await f.Client.GenerateOrderStatusReportsAsync(_btc, _time.Add(TimeSpan.FromDays(2)), null, true, CancellationToken.None));
        f.Reply = _ => $"[{GatePayloads.SpotOrder("t-O-1", "closed", "0", "filled")}]";
        Assert.Equal(OrderStatus.Filled, Assert.Single(await f.Client.GenerateOrderStatusReportsAsync(_btc, null, null, false, CancellationToken.None)).OrderStatus);
    }

    [Fact]
    public async Task A_balance_only_push_preserves_margin_in_use_and_clamps_it_to_the_new_total()
    {
        using Fixture f = new();
        f.Reply = _ => """{"currency":"USDT","total":"300","available":"220"}""";
        await OfflineVenue.Delegate<Func<CancellationToken, Task<string?>>>(f.Client, "PublishAccountStateAsync")(CancellationToken.None);
        Assert.Equal(80m, Assert.Single((await f.Sink.NextAccountStateAsync()).Balances).Locked.Amount);
        f.Push("HandleBalance", """{"balance":"305"}""");
        Assert.Equal(225m, Assert.Single((await f.Sink.NextAccountStateAsync()).Balances).Free.Amount);
        f.Push("HandleBalance", """{"balance":"60"}""");
        Assert.Equal(0m, Assert.Single((await f.Sink.NextAccountStateAsync()).Balances).Free.Amount);
    }

    [Fact]
    public async Task Spot_cache_entries_cannot_supply_a_contract_or_receive_derivative_leverage()
    {
        using Fixture spot = new(GateProductType.Spot);
        using Fixture derivative = new();
        await spot.Instruments.LoadAllAsync(CancellationToken.None);
        derivative.Runtime.TradingRuntime.Cache.AddInstrument(spot.Instruments.Find(_btc)!);
        var configured = OfflineVenue.Delegate<Func<IReadOnlyList<Instrument>>>(derivative.Client, "Configured");
        var find = OfflineVenue.Delegate<Func<MarketKey, Instrument?>>(derivative.Client, "Find");
        Assert.Empty(configured());
        Assert.Null(find(_btc));
        await derivative.Instruments.LoadAllAsync(CancellationToken.None);
        Assert.Equal(InstrumentClass.Swap, find(_btc)!.InstrumentClass);
        Assert.All(configured(), contract => Assert.Equal(InstrumentClass.Swap, contract.InstrumentClass));
    }

    [Theory]
    [InlineData(GateProductType.Futures)]
    [InlineData(GateProductType.Spot)]
    public async Task A_trade_identifies_both_legs_but_each_leg_is_recorded_once(GateProductType product)
    {
        using Fixture f = new(product);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Add("O-1");
        f.Add("O-2", OrderSide.Sell);
        foreach (int i in new[] { 1, 1, 2, 2 })
        {
            f.Push("HandleUserTrade", JsonSerializer.Serialize(new
            {
                text = $"t-O-{i}", order_id = i, id = 1001, price = 83000, amount = ".01", size = i == 1 ? 100 : -100,
                side = i == 1 ? "buy" : "sell", create_time = 1790350000.1m, create_time_ms = 1790350000100L,
            }));
        }
        Assert.Equal([OrderSide.Buy, OrderSide.Sell], f.Sink.AllOrderEvents.Cast<OrderFilled>().Select(e => e.OrderSide));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-0.007")]
    [InlineData("1.2")]
    public async Task The_reported_fee_including_a_rebate_or_zero_overrides_the_public_rate(string fee)
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Add("O-1");
        f.Push("HandleUserTrade", JsonSerializer.Serialize(new
        {
            text = "t-O-1", order_id = 1, id = 1001, price = 83000, size = 500, create_time = 1790350000.1m, fee,
        }));
        Assert.Equal(decimal.Parse(fee, System.Globalization.CultureInfo.InvariantCulture),
            Assert.IsType<OrderFilled>(Assert.Single(f.Sink.AllOrderEvents)).Commission.Amount);
    }

    [Theory]
    [InlineData(GateProductType.Futures)]
    [InlineData(GateProductType.Spot)]
    public async Task A_refused_cancel_reports_the_attempt_and_its_rejection(GateProductType product)
    {
        using Fixture f = new(product);
        f.Reply = _ => throw new GateApiException("REFUSED", "synthetic refusal", 400);
        await f.Client.CancelOrderAsync(new CancelOrder(f.Runtime.Services.ModuleHostId, _strategy, _btc, new ClientOrderId("O-1"),
            new VenueOrderId("1"), null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        Assert.Collection(f.Sink.AllOrderEvents,
            first => Assert.IsType<OrderPendingCancel>(first),
            last => Assert.Contains("synthetic refusal", Assert.IsType<OrderCancelRejected>(last).Reason, StringComparison.Ordinal));
    }

    private static long Parameter(Uri uri, string name, long fallback = 0)
    {
        foreach (string pair in uri.Query.TrimStart('?').Split('&'))
        {
            string[] parts = pair.Split('=', 2);
            if (parts.Length == 2 && parts[0] == name)
            {
                return long.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        return fallback;
    }

    private static string Fill(int id, long at, bool spot, bool timed) => spot
        ? JsonSerializer.Serialize(new { id, order_id = 1, currency_pair = "BTC_USDT", create_time_ms = at, amount = ".01", price = "83000", side = "buy" })
        : timed
            ? JsonSerializer.Serialize(new { trade_id = id, order_id = 1, contract = "BTC_USDT", create_time = at / 1000m, size = 10, price = "83000" })
            : JsonSerializer.Serialize(new { id, order_id = 1, contract = "BTC_USDT", create_time = at / 1000m, size = 10, price = "83000" });

    [Fact]
    public async Task Spot_fill_bounds_are_inclusive_at_the_actual_subsecond_precision()
    {
        using Fixture f = new(GateProductType.Spot);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Reply = _ => "[" + string.Join(",", Enumerable.Range(1, 4).Select(id => Fill(id, 1699999999000L + id, true, false))) + "]";
        var reports = await f.Client.GenerateFillReportsAsync(_btc, null,
            UnixNanos.FromMilliseconds(1699999999002L), UnixNanos.FromMilliseconds(1699999999003L), CancellationToken.None);
        Assert.Equal(["2", "3"], reports.Select(row => row.TradeId.Value).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(GateProductType.Spot)]
    [InlineData(GateProductType.Futures)]
    public async Task Fill_history_discards_invalid_rows_before_reserving_the_execution(GateProductType product)
    {
        using Fixture f = new(product);
        await f.Instruments.LoadAllAsync(default);
        f.Reply = _ => product == GateProductType.Spot
            ? """
                [{"id":7,"order_id":1,"currency_pair":"BTC_USDT","create_time_ms":1700000000000,"price":"0","amount":"0.01","side":"sell"},
                 {"id":7,"order_id":1,"currency_pair":"BTC_USDT","create_time_ms":1700000000000,"price":"83000","amount":"0.01","side":"sell"},
                 {"id":8,"order_id":1,"currency_pair":"BTC_USDT","create_time_ms":1700000000001,"price":"83000","amount":"0","side":"sell"}]
                """
            : """
                [{"id":7,"order_id":1,"contract":"BTC_USDT","create_time":1700000000,"price":"0","size":-100},
                 {"id":7,"order_id":1,"contract":"BTC_USDT","create_time":1700000000,"price":"83000","size":-100},
                 {"id":8,"order_id":1,"contract":"BTC_USDT","create_time":1700000001,"price":"83000","size":0}]
                """;

        var fill = Assert.Single(await f.Client.GenerateFillReportsAsync(_btc, null, null, null, default));

        Assert.Equal("7", fill.TradeId.Value);
        Assert.Equal(OrderSide.Sell, fill.OrderSide);
        Assert.Equal(0.01m, fill.LastQty.Value);
        Assert.Equal(83000m, fill.LastPx.Value);
    }

    [Theory]
    [InlineData(GateProductType.Spot)]
    [InlineData(GateProductType.Futures)]
    public async Task A_full_page_of_unusable_fills_does_not_hide_a_corrected_execution(GateProductType product)
    {
        using Fixture f = new(product);
        await f.Instruments.LoadAllAsync(default);
        bool spot = product == GateProductType.Spot;
        object Row(int id, decimal price, decimal size) => spot
            ? new { id, order_id = 1, currency_pair = "BTC_USDT", create_time_ms = 1700000000000L, price, amount = size, side = "sell" }
            : new { id, order_id = 1, contract = "BTC_USDT", create_time = 1700000000, price, size = -size };
        int pages = 0;
        f.Reply = uri =>
        {
            pages++;
            if ((spot ? Parameter(uri, "page") : Parameter(uri, "offset")) == (spot ? 1 : 0))
            {
                return JsonSerializer.Serialize(Enumerable.Range(1, 100).Select(id => Row(id, 0m, 1m)));
            }

            var corrected = Row(7, 83000m, spot ? 0.01m : 100m);
            return JsonSerializer.Serialize(new[]
            {
                Row(7, 0.001m, 1m), Row(7, 83000m, spot ? 0.0000001m : 0m),
                corrected, corrected, Row(101, 83000m, spot ? 0.0000001m : 0m),
            });
        };

        var fill = Assert.Single(await f.Client.GenerateFillReportsAsync(_btc, null, null, null, default));
        Assert.Equal(2, pages);
        Assert.Equal("7", fill.TradeId.Value);
        Assert.Equal(OrderSide.Sell, fill.OrderSide);
        Assert.Equal(83000m, fill.LastPx.Value);
        Assert.Equal(0.01m, fill.LastQty.Value);
    }

    [Theory]
    [InlineData(GateProductType.Spot)]
    [InlineData(GateProductType.Futures)]
    public async Task Every_fill_on_pages_beyond_the_first_hundred_reaches_reconciliation(GateProductType product)
    {
        using Fixture f = new(product);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        bool spot = product == GateProductType.Spot;
        f.Reply = uri =>
        {
            bool timed = uri.AbsolutePath.EndsWith("my_trades_timerange", StringComparison.Ordinal);
            int limit = Math.Min(1000, (int)Parameter(uri, "limit", 100));
            int offset = spot ? ((int)Parameter(uri, "page", 1) - 1) * limit : (int)Parameter(uri, "offset");
            if (!spot && !timed) { limit = Math.Min(limit, 100); offset = 0; }
            return "[" + string.Join(",", Enumerable.Range(1, 1200).Reverse().Skip(offset).Take(limit)
                .Select(id => Fill(id, 1699999998000L + id, spot, timed))) + "]";
        };
        var reports = await f.Client.GenerateFillReportsAsync(_btc, null,
            UnixNanos.FromSeconds(1699999998), TestTradingRuntime.Now, CancellationToken.None);
        Assert.Equal(1200, reports.Count);
        Assert.Equal(Enumerable.Range(1, 1200), reports.Select(row => int.Parse(row.TradeId.Value, System.Globalization.CultureInfo.InvariantCulture)).Order());
    }

    [Fact]
    public async Task A_long_spot_lookback_uses_bounded_contiguous_windows_through_now()
    {
        using Fixture f = new(GateProductType.Spot);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        const long day = 86400;
        const long now = 1700000000;
        long cursor = now - 80 * day;
        f.Reply = uri =>
        {
            long start = Parameter(uri, "from");
            long end = Parameter(uri, "to", start + 7 * day);
            Assert.Equal(cursor, start);
            Assert.InRange(end - start, 0, 30 * day - 1);
            cursor = end + 1;
            return "[" + string.Join(",", new[] { now - 78 * day, now - 2 }.Where(t => t >= start && t <= end)
                .Select(t => Fill((int)t, t * 1000, true, false))) + "]";
        };
        var fills = await f.Client.GenerateFillReportsAsync(_btc, null, UnixNanos.FromSeconds(cursor), null, CancellationToken.None);
        Assert.Equal(2, fills.Count);
        Assert.Equal(now + 1, cursor);
    }

    [Fact]
    public async Task Future_order_pages_suppress_overlap_without_losing_the_last_open_order()
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Reply = uri =>
        {
            int offset = (int)Parameter(uri, "offset");
            int count = Math.Min((int)Parameter(uri, "limit", 100), 100);
            var ids = Enumerable.Range(1, 100).Concat([100, 101]).Skip(offset).Take(count);
            return "[" + string.Join(",", ids.Select(id => GatePayloads.FuturesOrder("t-O-1", 500, left: 500)
                .Replace("900000001", id.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))) + "]";
        };
        var orders = await f.Client.GenerateOrderStatusReportsAsync(_btc, null, null, true, CancellationToken.None);
        Assert.Equal(101, orders.Count);
        Assert.Equal(101, orders.Select(r => r.VenueOrderId).Distinct().Count());
    }
}
