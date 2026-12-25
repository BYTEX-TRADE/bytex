using System.Text.Json;
using Bytex.Adapters.Kraken;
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

namespace Bytex.Adapters.Tests.Kraken;

public sealed class KrakenRecordedTests
{
    private static readonly MarketKey _btc = KrakenVenue.ToMarketKey("BTC/USD");
    private static readonly StrategyId _strategy = new("Probe-001");

    private static readonly MarketKey _perp = KrakenFuturesVenue.ToMarketKey("PF_XBTUSD");

    private sealed class Fixture : IDisposable
    {
        private readonly KrakenProductType _product;
        public TestTradingRuntime Runtime { get; } = new();
        public RecordingExecutionSink Sink { get; } = new();
        public RecordingDataSink Data { get; } = new();
        public IExecutionClient Client { get; }
        public IDataClient Feed { get; }
        public List<(Uri Uri, string Body)> Calls { get; } = [];
        public Func<Uri, string, string> Reply { get; set; } = (uri, _) => throw new InvalidDataException(uri.AbsolutePath);
        public OrderFactory Orders { get; }
        public MarketKey Key => _product == KrakenProductType.Spot ? _btc : _perp;
        public InstrumentProviderBase Instruments => OfflineVenue.Read<InstrumentProviderBase>(Client, "_instruments");
        public Task Account(string frame) => OfflineVenue.Delegate<Func<string, Task>>(Client, "HandleMessageAsync")(frame);
        public Task Market(string frame) => OfflineVenue.Delegate<Func<string, Task>>(Feed, "HandleMessageAsync")(frame);

        public Fixture(bool futures = false, decimal? leverage = null)
        {
            _product = futures ? KrakenProductType.Futures : KrakenProductType.Spot;
            string secret = Convert.ToBase64String(new byte[64]);
            Feed = new KrakenDataClientFactory().Create(new ClientId("DATA"), new KrakenDataClientConfig
            {
                ProductType = _product, ApiKey = "fixture", ApiSecret = secret, BaseUrlHttp = OfflineVenue.Origin,
            }, Runtime.Services);
            Client = new KrakenExecutionClientFactory().Create(new ClientId("SIM"), new KrakenExecutionClientConfig
            {
                ProductType = _product, ApiKey = "fixture", ApiSecret = secret, BaseUrlHttp = OfflineVenue.Origin, Leverage = leverage,
            }, Runtime.Services);
            Client.AttachSink(Sink);
            Feed.AttachSink(Data);
            foreach (object client in new object[] { Client, Feed })
            {
                KrakenHttp http = OfflineVenue.Read<KrakenHttp>(client, "_http");
                OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(http, "_http")).Respond =
                    (request, body) => request.RequestUri!.AbsolutePath switch
                    {
                        "/0/public/AssetPairs" => KrakenPayloads.AssetPairs,
                        "/0/public/Assets" => KrakenPayloads.Assets,
                        "/derivatives/api/v3/instruments" => KrakenPayloads.Instruments,
                        "/derivatives/api/v3/feeschedules" => KrakenPayloads.FeeSchedules,
                        _ => Answer(request.RequestUri, body),
                    };
            }
            Orders = new OrderFactory(Runtime.Services.ModuleHostId, _strategy, Runtime.Clock);
        }

        private string Answer(Uri uri, string body)
        {
            Calls.Add((uri, body));
            return Reply(uri, body);
        }

        public Order Add(string id, MarketKey? key = null)
        {
            var order = Orders.Limit(key ?? Key, OrderSide.Buy, new Quantity(.5m, 4), new Price(50000m, 1));
            TrackedOrders.Accept(order, Client.AccountId, id);
            Runtime.TradingRuntime.Cache.AddOrder(order);
            return order;
        }

        public Task Submit(Order order) => Client.SubmitOrderAsync(new SubmitOrder(order.ModuleHostId, order.StrategyId, order,
            null, null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);

        public void Dispose()
        {
            Feed.Dispose();
            Client.Dispose();
            Runtime.Dispose();
        }
    }

    [Fact]
    public async Task Best_quotes_subscribe_to_bid_or_offer_changes()
    {
        using Fixture f = new();
        await f.Feed.SubscribeAsync(Commands.Quotes(_btc), CancellationToken.None);
        var subscriptions = OfflineVenue.Read<Dictionary<string, object>>(f.Feed, "_subscriptions");
        Assert.Contains("\"event_trigger\":\"bbo\"", JsonSerializer.Serialize(Assert.Single(subscriptions).Value), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Displaced_book_levels_cannot_resurface_after_all_visible_levels_change()
    {
        using Fixture f = new();
        await OfflineVenue.Read<InstrumentProviderBase>(f.Feed, "_instruments").LoadAllAsync(CancellationToken.None);
        static object[] Levels(int price, int qty) => Enumerable.Range(price, 10).Select(p => (object)new { price = p, qty }).ToArray();
        Task Push(string type, object[] bids, object[] asks) => f.Market(JsonSerializer.Serialize(new
        {
            channel = "book", type, data = new[] { new { symbol = "BTC/USD", bids, asks, timestamp = "2026-09-25T18:00:00Z" } },
        }));
        await Push("snapshot", Levels(100, 1), Levels(121, 1));
        await Push("update", [new { price = 110, qty = 1 }], [new { price = 120, qty = 1 }]);
        await Push("update", [.. Levels(101, 0), .. Levels(90, 2)], [.. Levels(120, 0), .. Levels(131, 2)]);
        var quote = Assert.IsType<QuoteTick>(f.Data.TakeData().Last());
        Assert.Equal((99m, 131m), (quote.Bid.Value, quote.Ask.Value));
    }

    [Fact]
    public async Task A_candle_snapshot_only_seeds_the_last_forming_interval()
    {
        using Fixture f = new();
        await OfflineVenue.Read<InstrumentProviderBase>(f.Feed, "_instruments").LoadAllAsync(CancellationToken.None);
        var series = new CandleSeries(_btc, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last), CandleOrigin.Provider);
        await f.Feed.SubscribeAsync(Commands.Bars(series), CancellationToken.None);
        static string Frame(string type, params int[] minutes) => JsonSerializer.Serialize(new
        {
            channel = "ohlc", type, data = minutes.Select(m => new
            {
                symbol = "BTC/USD", interval = 1, timestamp = $"2026-09-25T18:{m:D2}:00Z",
                open = 100, close = 100 + m, low = 95, high = 110, volume = 2,
            }),
        });
        await f.Market(Frame("snapshot", 1, 2, 3));
        Assert.Empty(f.Data.TakeData());
        await f.Market(Frame("update", 4));
        Assert.Equal(103m, Assert.Single(f.Data.TakeData().OfType<Bar>(), b => !b.IsRevision).Close.Value);
    }

    [Fact]
    public async Task Futures_disconnect_discards_the_interrupted_candle_before_the_next_update()
    {
        using Fixture f = new(true);
        await OfflineVenue.Read<InstrumentProviderBase>(f.Feed, "_instruments").LoadAllAsync(CancellationToken.None);
        var series = new CandleSeries(_perp, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last), CandleOrigin.Provider);
        await f.Feed.SubscribeAsync(Commands.Bars(series), CancellationToken.None);
        await f.Market(KrakenPayloads.FuturesCandleSnapshot);
        Assert.Empty(f.Data.TakeData());

        await f.Feed.DisconnectAsync(CancellationToken.None);
        await f.Feed.SubscribeAsync(Commands.Bars(series), CancellationToken.None);
        await f.Market(KrakenPayloads.FuturesCandle(1790359980000, "101", "104", "99", "103", "2"));
        Assert.Empty(f.Data.TakeData());

        await f.Market(KrakenPayloads.FuturesCandle(1790360040000, "103", "108", "102", "107", "3"));
        var bar = Assert.IsType<Bar>(Assert.Single(f.Data.TakeData()));
        Assert.Equal(103m, bar.Close.Value);
        Assert.False(bar.IsRevision);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    public async Task Futures_reconnect_does_not_publish_a_closed_candle_twice(bool closedByTimer, int skippedMinutes)
    {
        const long nextOpen = 1790359980000;
        const long minute = 60_000;
        using Fixture f = new(true);
        await OfflineVenue.Read<InstrumentProviderBase>(f.Feed, "_instruments").LoadAllAsync(CancellationToken.None);
        var series = new CandleSeries(_perp, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last), CandleOrigin.Provider);
        await f.Feed.SubscribeAsync(Commands.Bars(series), CancellationToken.None);
        await f.Market(KrakenPayloads.FuturesCandleSnapshot);
        if (closedByTimer)
        {
            f.Runtime.Clock.SetTime(UnixNanos.FromMilliseconds(nextOpen + 2_000));
            OfflineVenue.Delegate<Action>(f.Feed, "CloseDueCandles")();
        }
        else
        {
            await f.Market(KrakenPayloads.FuturesCandle(nextOpen, "101", "104", "99", "103", "2"));
        }

        var first = Assert.IsType<Bar>(Assert.Single(f.Data.TakeData()));
        Assert.Equal(UnixNanos.FromMilliseconds(nextOpen), first.EventTime);
        Assert.False(first.IsRevision);

        await f.Feed.DisconnectAsync(CancellationToken.None);
        await f.Feed.SubscribeAsync(Commands.Bars(series), CancellationToken.None);
        await f.Market(KrakenPayloads.FuturesCandleSnapshot);

        // The first fresh update can replace the interrupted interval or skip it entirely.
        long freshOpen = nextOpen + (skippedMinutes * minute);
        await f.Market(KrakenPayloads.FuturesCandle(freshOpen, "103", "108", "102", "107", "3"));
        Assert.Empty(f.Data.TakeData());

        await f.Market(KrakenPayloads.FuturesCandle(freshOpen + minute, "107", "110", "105", "109", "4"));
        var next = Assert.IsType<Bar>(Assert.Single(f.Data.TakeData()));
        Assert.Equal(UnixNanos.FromMilliseconds(freshOpen + minute), next.EventTime);
        Assert.Equal(107m, next.Close.Value);
        Assert.False(next.IsRevision);
    }

    [Fact]
    public async Task A_ticker_is_released_only_after_quote_mark_and_funding_are_done()
    {
        using Fixture f = new(true);
        var now = TestTradingRuntime.Now;
        var active = OfflineVenue.Read<Dictionary<string, (string, string?)>>(f.Feed, "_subscriptions");
        await f.Feed.SubscribeAsync(Commands.Mark(_perp), CancellationToken.None);
        await f.Feed.SubscribeAsync(Commands.Quotes(_perp), CancellationToken.None);
        await f.Feed.SubscribeAsync(new SubscribeFundingRates(_perp, null, Guid.NewGuid(), now), CancellationToken.None);
        await f.Feed.UnsubscribeAsync(new UnsubscribeMarkPrices(_perp, null, Guid.NewGuid(), now), CancellationToken.None);
        Assert.Single(active);
        await f.Feed.UnsubscribeAsync(new UnsubscribeQuoteTicks(_perp, null, Guid.NewGuid(), now), CancellationToken.None);
        Assert.Single(active);
        await f.Feed.UnsubscribeAsync(new UnsubscribeFundingRates(_perp, null, Guid.NewGuid(), now), CancellationToken.None);
        Assert.Empty(active);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_blank_amendment_never_reaches_the_transport(bool futures)
    {
        using Fixture f = new(futures);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        var o = f.Add("901");
        f.Reply = (_, _) => futures ? KrakenPayloads.EditOrder() : KrakenPayloads.Envelope("{}");
        await f.Client.ModifyOrderAsync(new ModifyOrder(o.ModuleHostId, _strategy, f.Key, o.ClientOrderId, o.VenueOrderId,
            null, null, null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        Assert.Empty(f.Calls);
        Assert.IsType<OrderModifyRejected>(Assert.Single(f.Sink.AllOrderEvents));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancel_failures_are_reported_to_the_order_owner(bool futures)
    {
        using Fixture f = new(futures);
        var o = f.Add("901");
        f.Reply = (_, _) => futures ? """{"result":"success","cancelStatus":{"status":"notFound"}}""" : KrakenPayloads.Error("EOrder:Unknown order");
        await f.Client.CancelOrderAsync(new CancelOrder(o.ModuleHostId, _strategy, f.Key, o.ClientOrderId,
            o.VenueOrderId, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        Assert.Collection(f.Sink.AllOrderEvents,
            e => Assert.IsType<OrderPendingCancel>(e),
            e => Assert.IsType<OrderCancelRejected>(e));
    }

    [Theory]
    [InlineData("scheduled", TimeInForce.Gtd)]
    [InlineData("immediate", TimeInForce.Fok)]
    [InlineData("iceberg", TimeInForce.Gtc)]
    public async Task Spot_policy_and_display_instructions_are_preserved(string kind, TimeInForce tif)
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Reply = (_, _) => KrakenPayloads.AddOrder;
        await f.Submit(f.Orders.Limit(_btc, OrderSide.Buy, new Quantity(.5m, 1), new Price(50000m, 1), tif,
            expireTime: tif == TimeInForce.Gtd ? UnixNanos.FromSeconds(1700000060) : null,
            displayQuantity: kind == "iceberg" ? new Quantity(.1m, 1) : null));
        string body = Assert.Single(f.Calls).Body;
        if (kind == "iceberg")
        {
            Assert.Contains("ordertype=iceberg", body, StringComparison.Ordinal);
            Assert.Contains("displayvol=0.1", body, StringComparison.Ordinal);
            Assert.Contains("volume=0.5", body, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("timeinforce=" + (tif == TimeInForce.Fok ? "FOK" : "GTD"), body, StringComparison.Ordinal);
            if (tif == TimeInForce.Gtd) { Assert.Contains("expiretm=1700000060", body, StringComparison.Ordinal); }
        }
    }

    [Theory]
    [InlineData(TimeInForce.Fok, false, false)]
    [InlineData(TimeInForce.Gtd, false, false)]
    [InlineData(TimeInForce.Ioc, true, false)]
    [InlineData(TimeInForce.Ioc, false, true)]
    [InlineData(TimeInForce.Gtc, true, true)]
    public async Task Unsupported_futures_policies_are_refused_before_sending(TimeInForce tif, bool postOnly, bool trigger)
    {
        using Fixture f = new(true);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Reply = (_, _) => KrakenPayloads.SendOrder();
        var size = new Quantity(.5m, 4);
        var price = new Price(50000m, 1);
        await f.Submit(trigger
            ? f.Orders.StopLimit(_perp, OrderSide.Buy, size, price, price, timeInForce: tif, postOnly: postOnly)
            : f.Orders.Limit(_perp, OrderSide.Buy, size, price, tif,
                expireTime: tif == TimeInForce.Gtd ? UnixNanos.FromSeconds(1700000060) : null, postOnly: postOnly));
        Assert.Empty(f.Calls);
        Assert.IsType<OrderRejected>(Assert.Single(f.Sink.AllOrderEvents));
    }

    [Fact]
    public async Task Removing_an_order_by_venue_id_distinguishes_cancellation_from_completion()
    {
        using Fixture f = new(true);
        var order = f.Add("901");
        await f.Account("""{"feed":"open_orders","order_id":"901","is_cancel":true,"reason":"full_fill"}""");
        Assert.Empty(f.Sink.AllOrderEvents);
        await f.Account("""{"feed":"open_orders","order_id":"901","is_cancel":true,"reason":"cancelled_by_user"}""");
        Assert.Equal(order.ClientOrderId, Assert.IsType<OrderCanceled>(Assert.Single(f.Sink.AllOrderEvents)).ClientOrderId);
    }

    [Fact]
    public async Task An_edited_order_updates_total_size_and_prices()
    {
        using Fixture f = new(true);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Add("901");
        await f.Account("""
            {"feed":"open_orders","reason":"edited_by_user","order":{"order_id":"901","qty":0.2,"filled":0.1,"limit_price":49500,"stop_price":49700}}
            """);
        var update = Assert.IsType<OrderUpdated>(Assert.Single(f.Sink.AllOrderEvents));
        Assert.Equal((.3m, 49500m, 49700m), (update.Quantity.Value, update.Price!.Value.Value, update.TriggerPrice!.Value.Value));
    }

    [Fact]
    public async Task The_spot_engine_can_restate_an_orders_volume()
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        var o = f.Add("OQCLML-BW3P3-BUCMWZ");
        await f.Account(KrakenPayloads.Execution(o.ClientOrderId.Value, "restated")
            .Replace("\"order_qty\":0.5", "\"order_qty\":0.3", StringComparison.Ordinal));
        var update = Assert.IsType<OrderUpdated>(Assert.Single(f.Sink.AllOrderEvents));
        Assert.Equal(.3m, update.Quantity.Value);
    }

    [Fact]
    public async Task An_unresolved_fill_can_be_redelivered_after_order_adoption_once()
    {
        using Fixture f = new(true);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        const string frame = """{"feed":"fills","fills":[{"order_id":"901","fill_id":"F1","qty":0.1,"price":50200,"buy":true}]}""";
        await f.Account(frame);
        Assert.Empty(f.Sink.AllOrderEvents);
        f.Add("901");
        await f.Account(frame);
        await f.Account(frame);
        Assert.IsType<OrderFilled>(Assert.Single(f.Sink.AllOrderEvents));
    }

    [Theory]
    [InlineData("-0.007")]
    [InlineData("0")]
    [InlineData("0.12")]
    public async Task A_futures_fill_reports_the_charged_amount_and_currency(string amount)
    {
        using Fixture f = new(true);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Add("901");
        await f.Account($$"""
            {"feed":"fills","fills":[{"order_id":"901","fill_id":"F1","qty":0.1,"price":50200,"buy":true,"fee_paid":"{{amount}}","fee_currency":"BTC"}]}
            """);
        var charge = Assert.IsType<OrderFilled>(Assert.Single(f.Sink.AllOrderEvents)).Commission;
        Assert.Equal("BTC", charge.Currency.Code);
        Assert.Equal(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), charge.Amount);
    }

    [Theory]
    [InlineData("", "USD", "12.5")]
    [InlineData(",\"fees\":[{\"asset\":\"BTC\",\"qty\":\"0.00015\"}]", "BTC", "0.00015")]
    [InlineData(",\"fees\":[{\"asset\":\"ETH\",\"qty\":\"0\"}]", "ETH", "0")]
    public async Task Non_dollar_pairs_keep_the_actual_fee_asset_or_the_dollar_equivalent(string fees, string expected, string amount)
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        var order = f.Add("OQCLML-BW3P3-BUCMWZ", KrakenVenue.ToMarketKey("ETH/BTC"));
        await f.Account(KrakenPayloads.Execution(order.ClientOrderId.Value, "trade",
            ",\"last_qty\":0.1,\"last_price\":0.034,\"fee_usd_equiv\":12.50,\"exec_id\":\"trade-1\"" + fees));
        var charge = Assert.IsType<OrderFilled>(Assert.Single(f.Sink.AllOrderEvents)).Commission;
        Assert.Equal(expected, charge.Currency.Code);
        Assert.Equal(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), charge.Amount);
    }

    [Fact]
    public async Task A_balance_without_a_hold_retains_the_existing_reservation_up_to_the_total()
    {
        using Fixture f = new();
        await f.Account("""{"channel":"balances","data":[{"asset":"USD","balance":1000,"hold_trade":250}]}""");
        await f.Sink.NextAccountStateAsync();
        await f.Account("""{"channel":"balances","data":[{"asset":"USD","balance":900}]}""");
        Assert.Equal(250m, Assert.Single((await f.Sink.NextAccountStateAsync()).Balances).Locked.Amount);
        await f.Account("""{"channel":"balances","data":[{"asset":"USD","balance":12}]}""");
        Assert.Equal(0m, Assert.Single((await f.Sink.NextAccountStateAsync()).Balances).Free.Amount);
    }

    [Fact]
    public async Task Earn_wallet_amounts_are_unavailable_to_spot_trading()
    {
        using Fixture f = new();
        await f.Account("""
            {"channel":"balances","type":"snapshot","data":[{"asset":"USD","balance":500,"wallets":[
                {"type":"spot","balance":212},{"type":"earn","balance":288}]}]}
            """);
        var balance = Assert.Single((await f.Sink.NextAccountStateAsync()).Balances);
        Assert.Equal((212m, 212m), (balance.Total.Amount, balance.Free.Amount));
    }

    [Fact]
    public async Task Spot_instruments_cannot_supply_futures_leverage_or_route_an_order()
    {
        using Fixture spot = new();
        using Fixture f = new(true, leverage: 3m);
        await spot.Instruments.LoadAllAsync(CancellationToken.None);
        var pair = spot.Instruments.Find(_btc)!;
        f.Runtime.TradingRuntime.Cache.AddInstrument(pair);
        await OfflineVenue.Delegate<Func<CancellationToken, Task>>(f.Client, "ApplyLeverageAsync")(CancellationToken.None);
        f.Reply = (_, _) => KrakenPayloads.SendOrder();
        await f.Submit(f.Orders.Limit(_btc, OrderSide.Buy, pair.MakeQuantity(.1m), pair.MakePrice(50000m)));
        Assert.Empty(f.Calls);
        Assert.IsType<OrderRejected>(Assert.Single(f.Sink.AllOrderEvents));
    }

    [Theory]
    [InlineData("stp", OrderType.StopLimit, TimeInForce.Gtc, false)]
    [InlineData("take_profit", OrderType.LimitIfTouched, TimeInForce.Gtc, false)]
    [InlineData("post", OrderType.Limit, TimeInForce.Gtc, true)]
    [InlineData("ioc", OrderType.Limit, TimeInForce.Ioc, false)]
    public async Task Futures_reports_preserve_policy_price_roles_and_last_update(string type, OrderType kind, TimeInForce tif, bool post)
    {
        using Fixture f = new(true);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Reply = (_, _) => KrakenPayloads.OpenOrders("client").Replace("\"lmt\"", $"\"{type}\",\"stopPrice\":49000", StringComparison.Ordinal);
        var row = Assert.Single(await f.Client.GenerateOrderStatusReportsAsync(null, null, null, true, CancellationToken.None));
        Assert.Equal((kind, tif, post), (row.OrderType, row.TimeInForce, row.PostOnly));
        Assert.Equal((49000m, 50000m), (row.TriggerPrice!.Value.Value, row.Price!.Value.Value));
        Assert.Equal(row.TsAccepted.AddNanos(UnixNanos.NanosPerSecond), row.TsLast);
    }

    [Fact]
    public async Task A_futures_snapshot_does_not_hide_older_resting_orders()
    {
        using Fixture f = new(true);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Reply = (uri, _) => uri.AbsolutePath.Split('/').Last() switch
        {
            "openorders" => KrakenPayloads.OpenOrders("client"),
            "fills" => """{"result":"success","fills":[]}""",
            "openpositions" => """{"result":"success","openPositions":[]}""",
            _ => throw new InvalidDataException(),
        };
        var snapshot = await f.Client.GenerateMassStatusAsync(UnixNanos.FromSeconds(1800000000), CancellationToken.None);
        Assert.Single(snapshot!.OrderReports);
    }

    [Fact]
    public async Task Futures_fill_history_follows_the_oldest_timestamp_including_a_duplicate_boundary()
    {
        using Fixture f = new(true);
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        static object Fill(int i) => new
        {
            symbol = "PF_XBTUSD", fill_id = $"F-{i}", order_id = "901", side = "buy", size = .1m, price = 50000,
            fillTime = DateTimeOffset.FromUnixTimeSeconds(1700000000 - i).ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        };
        f.Reply = (uri, _) => JsonSerializer.Serialize(new
        {
            result = "success", fills = uri.Query.Contains("lastFillTime=", StringComparison.Ordinal)
                ? Enumerable.Range(99, 3).Select(Fill) : Enumerable.Range(0, 100).Select(Fill),
        });
        var rows = await f.Client.GenerateFillReportsAsync(null, null, null, TestTradingRuntime.Now, CancellationToken.None);
        Assert.Equal(102, rows.Count);
        Assert.Equal(102, rows.Select(x => x.TradeId).Distinct().Count());
        Assert.Equal(2, f.Calls.Count);
    }

    private static string SpotOrder(string kind = "stop-loss-limit", string status = "pending", string pair = "BTC/USD") =>
        JsonSerializer.Serialize(new
        {
            descr = new { pair, type = "buy", ordertype = kind, price = "49000", price2 = "50000" },
            opentm = 1700000000, closetm = 1700000002.25m, vol = ".1", oflags = "fcib,post", timeinforce = "IOC", status,
        });

    [Theory]
    [InlineData("stop-loss-limit")]
    [InlineData("take-profit-limit")]
    [InlineData("stop-loss")]
    [InlineData("take-profit")]
    public async Task Spot_trigger_limits_status_and_completion_time_round_trip(string kind)
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Reply = (_, _) => KrakenPayloads.Envelope($"{{\"901\":{SpotOrder(kind)}}}");
        var report = await f.Client.GenerateOrderStatusReportAsync(_btc, null, new VenueOrderId("901"), CancellationToken.None);
        Assert.Equal(OrderStatus.Submitted, report!.OrderStatus);
        Assert.Equal(49000m, report.TriggerPrice!.Value.Value);
        if (kind.EndsWith("-limit", StringComparison.Ordinal)) { Assert.Equal(50000m, report.Price!.Value.Value); }
        else { Assert.Null(report.Price); }
        Assert.Equal(TimeInForce.Ioc, report.TimeInForce);
        Assert.True(report.PostOnly);
        Assert.Equal(UnixNanos.FromMilliseconds(1700000002250), report.TsLast);
    }

    [Fact]
    public async Task A_combined_view_reads_unbounded_open_orders_before_history()
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Reply = (uri, _) => uri.AbsolutePath.EndsWith("OpenOrders", StringComparison.Ordinal)
            ? KrakenPayloads.Envelope($"{{\"open\":{{\"A\":{SpotOrder(status: "open")}}}}}")
            : KrakenPayloads.Envelope($"{{\"closed\":{{\"B\":{SpotOrder(status: "closed")}}}}}");
        var rows = await f.Client.GenerateOrderStatusReportsAsync(null, UnixNanos.FromSeconds(1700000001),
            UnixNanos.FromSeconds(1700000003), false, CancellationToken.None);
        Assert.Equal(["A", "B"], rows.Select(x => x.VenueOrderId.Value));
        Assert.DoesNotContain("start=", f.Calls[0].Body, StringComparison.Ordinal);
        Assert.DoesNotContain("end=", f.Calls[0].Body, StringComparison.Ordinal);
        Assert.Contains("start=", f.Calls[1].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closed_order_offset_counts_raw_rows_before_symbol_filtering()
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Reply = (uri, body) => KrakenPayloads.Envelope(uri.AbsolutePath.EndsWith("OpenOrders", StringComparison.Ordinal)
            ? """{"open":{}}"""
            : body.Contains("ofs=2", StringComparison.Ordinal)
                ? $"{{\"closed\":{{\"B\":{SpotOrder()},\"C\":{SpotOrder()}}},\"count\":4}}"
                : $"{{\"closed\":{{\"A\":{SpotOrder(pair: "ETH/BTC")},\"B\":{SpotOrder()}}},\"count\":4}}");
        var rows = await f.Client.GenerateOrderStatusReportsAsync(_btc, null, null, false, CancellationToken.None);
        Assert.Equal(["B", "C"], rows.Select(x => x.VenueOrderId.Value));
    }

    private static string Trade(decimal time, bool maker = false) => JsonSerializer.Serialize(new
    {
        pair = "BTC/USD", ordertxid = "901", type = "buy", ordertype = maker ? "market" : "limit",
        time, vol = ".1", price = "50000", fee = "1", maker,
    });

    [Fact]
    public async Task The_maker_flag_has_priority_over_order_type()
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Reply = (_, _) => KrakenPayloads.Envelope($"{{\"trades\":{{\"A\":{Trade(1)},\"B\":{Trade(2, true)}}}}}");
        var rows = await f.Client.GenerateFillReportsAsync(null, null, null, null, CancellationToken.None);
        Assert.Equal([LiquiditySide.Taker, LiquiditySide.Maker], rows.Select(x => x.LiquiditySide));
    }

    [Fact]
    public async Task Trade_cursors_are_followed_without_double_counting_the_boundary()
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Reply = (_, body) => KrakenPayloads.Envelope(body.Contains("cursor=page2", StringComparison.Ordinal)
            ? $"{{\"trades\":{{\"A\":{Trade(1)},\"B\":{Trade(2)}}},\"cursor\":{{}}}}"
            : $"{{\"trades\":{{\"A\":{Trade(1)}}},\"cursor\":{{\"next\":\"page2\"}}}}");
        var rows = await f.Client.GenerateFillReportsAsync(null, null, null, null, CancellationToken.None);
        Assert.Equal(["A", "B"], rows.Select(x => x.TradeId.Value));
        Assert.All(f.Calls, c => Assert.Contains("with_cursor=true", c.Body, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Fractional_fill_windows_are_inclusive_without_truncating_the_end()
    {
        using Fixture f = new();
        await f.Instruments.LoadAllAsync(CancellationToken.None);
        f.Reply = (_, _) => KrakenPayloads.Envelope(
            $"{{\"trades\":{{\"A\":{Trade(101.199m)},\"B\":{Trade(101.2m)},\"C\":{Trade(101.8m)},\"D\":{Trade(101.801m)}}}}}");
        var rows = await f.Client.GenerateFillReportsAsync(null, null,
            UnixNanos.FromMilliseconds(101200), UnixNanos.FromMilliseconds(101800), CancellationToken.None);
        Assert.Equal(["B", "C"], rows.Select(x => x.TradeId.Value));
        Assert.Contains("end=102", Assert.Single(f.Calls).Body, StringComparison.Ordinal);
    }
}
