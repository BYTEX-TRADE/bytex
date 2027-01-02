using System.Text.Json.Nodes;
using Bytex.Adapters.Binance;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;

namespace Bytex.Adapters.Tests.Binance;

// Why: after a restart the engine believes whatever these reports say. Every venue status, order type and
// time in force must land on the right engine value, or reconciliation will cancel, duplicate or forget orders.
// Row shapes follow GET /api/v3/order, /openOrders, /myTrades and the futures /userTrades and /positionRisk.
public sealed class BinanceExecutionReportTests
{
    private static string OrderRow(string symbol = "BTCUSDT", string status = "NEW", string type = "LIMIT", string tif = "GTC", string executed = "0.00000000", string cumQuote = "0.00000000", string stopPrice = "0.00000000") => $$"""
        {"symbol":"{{symbol}}","orderId":4293153,"orderListId":-1,"clientOrderId":"O-20231114-001","price":"25000.10000000","origQty":"1.00000000","executedQty":"{{executed}}","cummulativeQuoteQty":"{{cumQuote}}","status":"{{status}}","timeInForce":"{{tif}}","type":"{{type}}","side":"SELL","stopPrice":"{{stopPrice}}","icebergQty":"0.00000000","time":1499827319559,"updateTime":1499827319999,"isWorking":true,"origQuoteOrderQty":"0.00000000"}
        """;

    private static async Task<OrderStatusReport> SingleReportAsync(BinanceExecRig rig, string row)
    {
        rig.Routes.On("GET", rig.OrderPath, row);
        OrderStatusReport? report = await rig.Client.GenerateOrderStatusReportAsync(rig.Instrument.Id, new ClientOrderId("O-20231114-001"), null, CancellationToken.None).WaitAsync(Wait.Timeout);
        return Assert.IsType<OrderStatusReport>(report);
    }

    [Fact]
    public async Task Asking_after_one_order_reaches_the_venue()
    {
        // The command a strategy sends when it wants to know what became of an order. It used to be answered here by
        // a completed task and no request at all, which reads to the caller exactly like a query that worked.
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        rig.Routes
            .On("GET", rig.OrderPath, OrderRow(status: "FILLED", executed: "1.00000000", cumQuote: "25000.10000000"))
            .On("GET", "/api/v3/myTrades", """
                [{"symbol":"BTCUSDT","id":28457,"orderId":4293153,"orderListId":-1,"price":"25000.10000000","qty":"1.00000000","quoteQty":"25000.10","commission":"0.00100000","commissionAsset":"BTC","time":1499865549590,"isBuyer":false,"isMaker":true,"isBestMatch":true}]
                """);

        await rig.Client.QueryOrderAsync(
            new QueryOrder(rig.TradingRuntime.Services.ModuleHostId, BinanceExecRig.Strategy, rig.Instrument.Id, new ClientOrderId("O-20231114-001"), null, null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None).WaitAsync(Wait.Timeout);

        RecordedRequest order = Assert.Single(rig.Server.RequestsTo(rig.OrderPath));
        BinanceExecRig.AssertParameters(order, "symbol=BTCUSDT;origClientOrderId=O-20231114-001", "orderId");
        BinanceExecRig.AssertSigned(order);

        // And that order's fills, by the id the venue gave it, so a fill this node missed is applied with the
        // venue's own trade id rather than worked out by subtraction.
        RecordedRequest trades = Assert.Single(rig.Server.RequestsTo("/api/v3/myTrades"));
        Assert.Equal("4293153", trades.Query("orderId"));
        BinanceExecRig.AssertSigned(trades);
    }

    [Fact]
    public async Task An_order_query_maps_identity_quantities_prices_and_times()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);

        OrderStatusReport report = await SingleReportAsync(rig, OrderRow(status: "PARTIALLY_FILLED", executed: "0.40000000", cumQuote: "10000.02000000"));

        RecordedRequest request = Assert.Single(rig.Server.Requests);
        BinanceExecRig.AssertParameters(request, "symbol=BTCUSDT;origClientOrderId=O-20231114-001", "orderId");
        BinanceExecRig.AssertSigned(request);
        Assert.Equal(new AccountId("BINANCE-SPOT"), report.AccountId);
        Assert.Equal(rig.Instrument.Id, report.MarketKey);
        Assert.Equal(new ClientOrderId("O-20231114-001"), report.ClientOrderId);
        Assert.Equal(new VenueOrderId("4293153"), report.VenueOrderId);
        Assert.Equal(OrderSide.Sell, report.OrderSide);
        Assert.Equal(new Quantity(1m, 5), report.Quantity);
        Assert.Equal(new Quantity(0.4m, 5), report.FilledQuantity);
        Assert.Equal(0.6m, report.LeavesQuantity.Value);
        Assert.Equal(new Price(25_000.10m, 2), report.Price);
        Assert.Null(report.TriggerPrice);
        Assert.Equal(25_000.05m, report.AvgPx); // cumulative quote 10000.02 / executed 0.4
        Assert.Equal(1_499_827_319_559_000_000L, report.TsAccepted.Value);
        Assert.Equal(1_499_827_319_999_000_000L, report.TsLast.Value);
        Assert.True(report.IsOpen);
    }

    [Fact]
    public async Task An_order_can_be_queried_by_venue_order_id_when_no_client_id_is_known()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        rig.Routes.On("GET", "/api/v3/order", OrderRow());

        await rig.Client.GenerateOrderStatusReportAsync(rig.Instrument.Id, null, new VenueOrderId("4293153"), CancellationToken.None).WaitAsync(Wait.Timeout);

        BinanceExecRig.AssertParameters(Assert.Single(rig.Server.Requests), "symbol=BTCUSDT;orderId=4293153", "origClientOrderId");
    }

    [Theory]
    [InlineData("NEW", OrderStatus.Accepted)]
    [InlineData("PARTIALLY_FILLED", OrderStatus.PartiallyFilled)]
    [InlineData("FILLED", OrderStatus.Filled)]
    [InlineData("CANCELED", OrderStatus.Canceled)]
    [InlineData("REJECTED", OrderStatus.Rejected)]
    [InlineData("EXPIRED", OrderStatus.Expired)]
    public async Task Every_documented_order_status_maps_to_its_engine_status(string venueStatus, OrderStatus expected)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);

        OrderStatusReport report = await SingleReportAsync(rig, OrderRow(status: venueStatus));

        Assert.Equal(expected, report.OrderStatus);
    }

    [Theory]
    [InlineData("MARKET", OrderType.Market)]
    [InlineData("LIMIT", OrderType.Limit)]
    [InlineData("LIMIT_MAKER", OrderType.Limit)]
    [InlineData("STOP_LOSS", OrderType.StopMarket)]
    [InlineData("STOP_LOSS_LIMIT", OrderType.StopLimit)]
    [InlineData("TAKE_PROFIT", OrderType.MarketIfTouched)]
    [InlineData("TAKE_PROFIT_LIMIT", OrderType.LimitIfTouched)]
    public async Task Every_spot_order_type_maps_back_to_the_engine_type_that_produces_it(string venueType, OrderType expected)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);

        OrderStatusReport report = await SingleReportAsync(rig, OrderRow(type: venueType));

        Assert.Equal(expected, report.OrderType);
    }

    [Theory]
    [InlineData("MARKET", OrderType.Market)]
    [InlineData("LIMIT", OrderType.Limit)]
    [InlineData("STOP_MARKET", OrderType.StopMarket)]
    [InlineData("STOP", OrderType.StopLimit)]
    [InlineData("TAKE_PROFIT_MARKET", OrderType.MarketIfTouched)]
    [InlineData("TRAILING_STOP_MARKET", OrderType.TrailingStopMarket)]
    public async Task Every_futures_order_type_maps_back_to_the_engine_type_that_produces_it(string venueType, OrderType expected)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);

        OrderStatusReport report = await SingleReportAsync(rig, OrderRow(type: venueType));

        Assert.Equal(expected, report.OrderType);
    }

    [Fact]
    public async Task A_futures_TAKE_PROFIT_order_is_reported_as_the_LimitIfTouched_it_was_submitted_as()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);

        OrderStatusReport report = await SingleReportAsync(rig, OrderRow(type: "TAKE_PROFIT", stopPrice: "26000.0"));

        Assert.Equal(OrderType.LimitIfTouched, report.OrderType);
    }

    [Theory]
    [InlineData("GTC", TimeInForce.Gtc, false)]
    [InlineData("IOC", TimeInForce.Ioc, false)]
    [InlineData("FOK", TimeInForce.Fok, false)]
    [InlineData("GTD", TimeInForce.Gtd, false)]
    [InlineData("GTX", TimeInForce.Gtc, true)]
    public async Task Every_time_in_force_maps_back_and_GTX_is_reported_as_post_only(string venueTif, TimeInForce expected, bool postOnly)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);

        OrderStatusReport report = await SingleReportAsync(rig, OrderRow(tif: venueTif));

        Assert.Equal(expected, report.TimeInForce);
        Assert.Equal(postOnly, report.PostOnly);
    }

    [Fact]
    public async Task A_stop_price_becomes_the_trigger_price()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);

        OrderStatusReport report = await SingleReportAsync(rig, OrderRow(type: "STOP_LOSS_LIMIT", stopPrice: "24000.00000000"));

        Assert.Equal(new Price(24_000m, 2), report.TriggerPrice);
    }

    [Fact]
    public async Task An_unknown_order_yields_no_report_rather_than_an_exception()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        rig.Routes.On("GET", "/api/v3/order", _ => StubResponse.Error(400, "{\"code\":-2013,\"msg\":\"Order does not exist.\"}"));

        OrderStatusReport? report = await rig.Client.GenerateOrderStatusReportAsync(rig.Instrument.Id, new ClientOrderId("O-404"), null, CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Null(report);
    }

    [Fact]
    public async Task Spot_mass_status_combines_open_orders_with_recent_trades_of_those_instruments()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        rig.Routes
            .On("GET", "/api/v3/openOrders", "[" + OrderRow(status: "PARTIALLY_FILLED", executed: "0.40000000", cumQuote: "10000.02") + "," + OrderRow(symbol: "DOGEUSDT") + "]")
            .On("GET", "/api/v3/myTrades", """
                [{"symbol":"BTCUSDT","id":28457,"orderId":4293153,"orderListId":-1,"price":"25000.05000000","qty":"0.40000000","quoteQty":"10000.02","commission":"0.00040000","commissionAsset":"BTC","time":1499865549590,"isBuyer":false,"isMaker":true,"isBestMatch":true}]
                """);
        UnixNanos since = UnixNanos.FromMilliseconds(1_499_000_000_000);

        ExecutionMassStatus? status = await rig.Client.GenerateMassStatusAsync(since, CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.NotNull(status);
        Assert.Equal(rig.Client.AccountId, status.AccountId);
        Assert.Equal(rig.Client.ClientId, status.ClientId);
        OrderStatusReport order = Assert.Single(status.OrderReports); // DOGEUSDT is not an instrument the node knows
        Assert.Equal(new ClientOrderId("O-20231114-001"), order.ClientOrderId);
        FillReport fill = Assert.Single(status.FillReports);
        Assert.Equal(order.VenueOrderId, fill.VenueOrderId);
        Assert.Equal(new TradeId("28457"), fill.TradeId);
        Assert.Equal(OrderSide.Sell, fill.OrderSide);
        Assert.Equal(new Quantity(0.4m, 5), fill.LastQty);
        Assert.Equal(new Price(25_000.05m, 2), fill.LastPx);
        Assert.Equal(new Money(0.0004m, Currencies.BTC), fill.Commission);
        Assert.Equal(LiquiditySide.Maker, fill.LiquiditySide);
        Assert.Equal(1_499_865_549_590_000_000L, fill.EventTime.Value);
        Assert.Empty(status.PositionReports);
        RecordedRequest trades = Assert.Single(rig.Server.RequestsTo("/api/v3/myTrades"));
        BinanceExecRig.AssertParameters(trades, "symbol=BTCUSDT;startTime=1499000000000", string.Empty);
        Assert.Null(Assert.Single(rig.Server.RequestsTo("/api/v3/openOrders")).Query("symbol"));
    }

    private static LimitOrder SubmittedSell(BinanceExecRig rig)
    {
        LimitOrder order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(1m), rig.Px(25_000.10m), clientOrderId: new ClientOrderId("O-20231114-001"));
        order.Apply(new OrderSubmitted(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, rig.Client.AccountId,
            Guid.NewGuid(), TestTradingRuntime.Now, TestTradingRuntime.Now));
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);
        return order;
    }

    [Fact]
    public async Task Mass_status_finds_a_submitted_order_that_filled_before_it_was_acknowledged()
    {
        // The placement was never answered and the stream event was lost: a filled order is not in openOrders, and
        // its market is not named by anything else, so it has to be asked for by the id this node gave it.
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        LimitOrder order = SubmittedSell(rig);
        rig.Routes
            .On("GET", "/api/v3/openOrders", "[]")
            .On("GET", rig.OrderPath, OrderRow(status: "FILLED", executed: "1.00000000", cumQuote: "25000.10000000"))
            .On("GET", "/api/v3/myTrades", """
                [{"symbol":"BTCUSDT","id":28457,"orderId":4293153,"orderListId":-1,"price":"25000.10000000","qty":"1.00000000","quoteQty":"25000.10","commission":"0.00100000","commissionAsset":"BTC","time":1700000001000,"isBuyer":false,"isMaker":true,"isBestMatch":true}]
                """);

        // A lookback that begins after the order was created would leave its fill out.
        UnixNanos since = new(order.CreatedTime.Value + 3_600 * UnixNanos.NanosPerSecond);
        ExecutionMassStatus? status = await rig.Client.GenerateMassStatusAsync(since, CancellationToken.None).WaitAsync(Wait.Timeout);
        rig.TradingRuntime.TradingRuntime.OrderCoordinator.ReconcileMassStatus(status!);

        long asked = long.Parse(Assert.Single(rig.Server.RequestsTo("/api/v3/myTrades")).Query("startTime")!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(asked <= order.CreatedTime.ToMilliseconds());
        Assert.Equal("O-20231114-001", Assert.Single(rig.Server.RequestsTo(rig.OrderPath)).Query("origClientOrderId"));
        Assert.Equal(OrderStatus.Filled, order.Status);
        Assert.Equal(new VenueOrderId("4293153"), order.VenueOrderId);
        Assert.Equal(new TradeId("28457"), Assert.Single(status!.FillReports).TradeId);
    }

    [Theory]
    [InlineData(400, "{\"code\":-2013,\"msg\":\"Order does not exist.\"}")]
    [InlineData(503, "{}")]
    public async Task Mass_status_survives_a_submitted_order_the_venue_cannot_answer_for(int httpStatus, string body)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        LimitOrder order = SubmittedSell(rig);
        rig.Routes
            .On("GET", "/api/v3/openOrders", "[]")
            .On("GET", rig.OrderPath, _ => StubResponse.Error(httpStatus, body));

        ExecutionMassStatus? status = await rig.Client.GenerateMassStatusAsync(null, CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Empty(status!.OrderReports);
        Assert.Equal(OrderStatus.Submitted, order.Status);
    }

    [Fact]
    public async Task Futures_fills_use_the_userTrades_field_names()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        rig.Routes.On("GET", "/fapi/v1/userTrades", """
            [{"buyer":false,"commission":"0.07819010","commissionAsset":"USDT","id":698759,"maker":false,"orderId":25851813,"price":"7819.0","qty":"0.002","quoteQty":"15.63802","realizedPnl":"-0.91539999","side":"SELL","positionSide":"BOTH","symbol":"BTCUSDT","time":1569514978020}]
            """);

        IReadOnlyList<FillReport> fills = await rig.Client.GenerateFillReportsAsync(rig.Instrument.Id, new VenueOrderId("25851813"), null, null, CancellationToken.None).WaitAsync(Wait.Timeout);

        FillReport fill = Assert.Single(fills);
        Assert.Equal(MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP"), fill.MarketKey);
        Assert.Equal(OrderSide.Sell, fill.OrderSide);
        Assert.Equal(LiquiditySide.Taker, fill.LiquiditySide);
        Assert.Equal(new Quantity(0.002m, 3), fill.LastQty);
        Assert.Equal(new Price(7819.0m, 1), fill.LastPx);
        Assert.Equal(new Money(0.0781901m, Currencies.USDT), fill.Commission);
        BinanceExecRig.AssertParameters(Assert.Single(rig.Server.Requests), "symbol=BTCUSDT;orderId=25851813", "startTime;endTime");
    }

    [Fact]
    public async Task Futures_positions_report_side_from_the_sign_of_positionAmt_and_skip_flat_rows()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        rig.Routes.On("GET", "/fapi/v2/positionRisk", """
            [
              {"symbol":"BTCUSDT","positionAmt":"-0.250","entryPrice":"25000.5","breakEvenPrice":"0.0","markPrice":"25100.0","unRealizedProfit":"-24.875","liquidationPrice":"0","leverage":"10","marginType":"cross","positionSide":"BOTH","updateTime":1625474304765},
              {"symbol":"ETHUSDT","positionAmt":"0.000","entryPrice":"0.0","markPrice":"0","unRealizedProfit":"0","leverage":"20","marginType":"cross","positionSide":"BOTH","updateTime":0}
            ]
            """);

        IReadOnlyList<PositionStatusReport> positions = await rig.Client.GeneratePositionStatusReportsAsync(null, null, null, CancellationToken.None).WaitAsync(Wait.Timeout);

        PositionStatusReport position = Assert.Single(positions);
        Assert.Equal(MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP"), position.MarketKey);
        Assert.Equal(PositionSide.Short, position.PositionSide);
        Assert.Equal(new Quantity(0.25m, 3), position.Quantity);
        Assert.Equal(-0.25m, position.SignedQuantity);
        Assert.Equal(25_000.5m, position.AvgPxOpen);
        Assert.Equal(1_625_474_304_765_000_000L, position.TsLast.Value);
    }

    [Fact]
    public async Task Spot_accounts_report_no_positions_without_calling_the_venue()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);

        IReadOnlyList<PositionStatusReport> positions = await rig.Client.GeneratePositionStatusReportsAsync(null, null, null, CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Empty(positions);
        Assert.Empty(rig.Server.Requests);
    }

    [Fact]
    public async Task An_open_order_on_a_dated_futures_contract_is_reported_under_its_dated_market_key()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        rig.TradingRuntime.TradingRuntime.Cache.AddInstrument(BinanceExecRig.DatedFuture());
        rig.Routes.On("GET", "/fapi/v1/openOrders", "[" + OrderRow(symbol: "BTCUSDT_250926") + "]");

        IReadOnlyList<OrderStatusReport> reports = await rig.Client.GenerateOrderStatusReportsAsync(null, null, null, openOnly: true, CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Equal(MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT_250926"), Assert.Single(reports).MarketKey);
    }

    [Theory]
    [InlineData("GTD", "1700003600123", 1700003600123000000L)]
    [InlineData("GTD", "\"1700003600123\"", 1700003600123000000L)]
    [InlineData("GTD", "0", null)]
    [InlineData("GTD", "null", null)]
    [InlineData("GTD", "9223372036854775807", null)]
    [InlineData("GTC", "1700003600123", null)]
    public async Task Futures_expiry_uses_only_a_valid_absolute_GTD_millisecond(string tif, string value, long? expected)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        JsonObject row = JsonNode.Parse(OrderRow(tif: tif))!.AsObject();
        row["goodTillDate"] = JsonNode.Parse(value);
        OrderStatusReport report = await SingleReportAsync(rig, row.ToJsonString());
        Assert.Equal(expected, report.ExpireTime?.Value);
        Assert.Equal(tif == "GTD" ? TimeInForce.Gtd : TimeInForce.Gtc, report.TimeInForce);
    }
}
