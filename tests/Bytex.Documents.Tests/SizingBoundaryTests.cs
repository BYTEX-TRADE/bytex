using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Bytex.Documents.Tests;

public sealed class SizingBoundaryTests
{
    private static CryptoPerpetual Perp(bool inverse = false) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol(inverse ? "BTCUSD" : "ETHUSDT"), Fixtures.Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = inverse ? Currencies.USD : Currencies.USDT,
        BaseCurrency = inverse ? Currencies.BTC : Currencies.ETH,
        IsInverse = inverse,
        PricePrecision = 1,
        SizePrecision = 3,
        PriceIncrement = new Price(0.5m, 1),
        SizeIncrement = new Quantity(0.001m, 3),
        MarginInit = 0.05m,
        MarginMaint = 0.01m,
    });

    private static AccountState State(AccountType type, params (Currency Currency, decimal Amount)[] money) =>
        new(new AccountId("SIM-001"), type, null, true,
            money.Select(item => AccountBalance.Of(new Money(item.Amount, item.Currency), Money.Zero(item.Currency))).ToList(),
            [], new Dictionary<string, string>(StringComparer.Ordinal), Guid.NewGuid(), default, default);

    private static MarginAccount Fund(NodeHarness h, decimal amount)
    {
        MarginAccount account = new(State(AccountType.Margin, (h.Market.SettlementCurrency, amount)));
        h.Store.AddAccount(account);
        return account;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Margin_closures_use_existing_position_with_no_free_quote(bool reduceOnly)
    {
        using NodeHarness h = new(Perp());
        Fund(h, 0m);
        h.Open(2m, 100m);
        var order = h.Create("act.order", new { side = "sell", onlyWhenFlat = false, reduceOnly, sizing = new { value = 3m } });
        h.Eval(order, 1, new() { ["trigger"] = true });
        Assert.Equal(2m, Assert.Single(h.Orders).Quantity.Value);
    }

    [Fact]
    public void Spot_sell_uses_free_base_units()
    {
        using NodeHarness h = new();
        h.Store.AddAccount(new CashAccount(State(AccountType.Cash, (Currencies.USDT, 0m), (Currencies.BTC, 0.19m))));
        var order = h.Create("act.order", new { side = "sell", sizing = new { value = 1m } });
        h.Eval(order, 1, new() { ["trigger"] = true });
        Assert.Equal(0.19m, Assert.Single(h.Orders).Quantity.Value);
    }

    [Theory]
    [InlineData("fixed", 100, 100)]
    [InlineData("notional", 5000, 5000)]
    [InlineData("percentOfBalance", 10, 5000)]
    [InlineData("riskPercent", 1, 2000)]
    public void Inverse_sizing_separates_contract_quote_cost_and_settlement_risk(string mode, int value, int expected)
    {
        using NodeHarness h = new(Perp(true));
        Fund(h, 1m);
        var order = h.Create("act.order", new { sizing = new { mode, value, maxPercentOfBalance = 20m } });
        h.Eval(order, 1, new() { ["trigger"] = true, ["stop"] = 40000m }, h.Candle(1, 50000m));
        Assert.Equal(expected, Assert.Single(h.Orders).Quantity.Value);
    }

    [Fact]
    public void An_unavailable_wired_entry_suppresses_risk_sizing_and_brackets()
    {
        using NodeHarness h = new();
        var sizing = h.Create("risk.sizing", new { sizing = new { value = 2m } }, ["entry"]);
        var result = h.Eval(sizing, 1, new() { ["entry"] = null });
        Assert.Equal(false, result["ok"]);
        Assert.False(result.ContainsKey("quantity"));
        var bracket = h.Create("act.bracket", inputs: ["entry"]);
        h.Eval(bracket, 1, new() { ["entry"] = null, ["trigger"] = true, ["stop"] = 90m, ["target"] = 110m });
        Assert.Empty(h.Orders);
    }

    [Fact]
    public void Secondary_risk_checks_consider_only_its_observed_prices()
    {
        using NodeHarness primary = new();
        using NodeHarness h = new(Perp());
        var position = h.Open(1m, 2000m);
        var exit = h.Create("risk.exit", new { stop = new { anchor = "percent", offset = new { value = 5m } } });
        h.Store.AddBar(h.Candle(2, 2010m));
        var result = h.Eval(exit, 1, new() { ["position"] = position.Id }, primary.Candle(1, 50000m));
        Assert.False(result.ContainsKey("rMultiple"));
        var next = h.Eval(exit, 2, bar: primary.Candle(2, 50000m));
        Assert.Equal(0.1m, next["rMultiple"]);
        Assert.Equal(1900m, next["stop"]);
        Assert.Empty(h.Modified);
    }

    [Fact]
    public void Max_orders_reserves_a_slot_from_submission_until_cancellation()
    {
        using NodeHarness h = new();
        var gate = h.Create("risk.maxOrders", new { max = 1 });

        Order Submit(OrderFactory factory, MarketKey market)
        {
            Order limit = factory.Limit(market, OrderSide.Buy, h.Market.MakeQuantity(1m), h.Market.MakePrice(95m));
            h.SubmitOrder(limit);
            limit.Apply(new OrderSubmitted(limit.ModuleHostId, limit.StrategyId, market, limit.ClientOrderId,
                null, Guid.NewGuid(), default, default));
            h.Store.UpdateOrder(limit);
            return limit;
        }

        void Check(int bar, decimal count, bool ok)
        {
            var frame = h.Eval(gate, bar);
            Assert.Equal(count, frame["count"]);
            Assert.Equal(ok, frame["ok"]);
        }

        Submit(new OrderFactory(h.OrderFactory.ModuleHostId, new StrategyId("Doc-002"), h.Clock), h.Market.Id);
        Submit(h.OrderFactory, Perp().Id);
        Check(1, 0m, true);

        Order order = Submit(h.OrderFactory, h.Market.Id);
        Check(2, 1m, false);
        order.Apply(new OrderAccepted(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
            new VenueOrderId("accepted"), null, Guid.NewGuid(), default, default));
        h.Store.UpdateOrder(order);
        Check(3, 1m, false);
        order.Apply(new OrderPendingCancel(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
            order.VenueOrderId, null, Guid.NewGuid(), default, default));
        h.Store.UpdateOrder(order);
        Check(4, 1m, false);
        order.Apply(new OrderCanceled(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
            order.VenueOrderId, null, Guid.NewGuid(), default, default));
        h.Store.UpdateOrder(order);
        Check(5, 0m, true);
    }

    [Fact]
    public void Inverse_exposure_limit_is_in_quote_currency()
    {
        using NodeHarness h = new(Perp(true));
        h.Open(1000m, 50000m);
        h.Store.AddBar(h.Candle(1, 50000m));
        var result = h.Eval(h.Create("risk.exposure", new { maxNotional = 500m }), 1);
        Assert.Equal(1000m, result["exposure"]);
        Assert.Equal(false, result["ok"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Bracket_budget_uses_exact_submitted_ticks(bool risk)
    {
        using NodeHarness h = new(Perp());
        Fund(h, 10000m);
        var bracket = h.Create("act.bracket", new { sizing = new { mode = risk ? "riskPercent" : "notional", value = risk ? 1 : 1000 } }, ["entry"]);
        h.Eval(bracket, 1, new() { ["trigger"] = true, ["entry"] = 99.8m, ["target"] = 110m, ["stop"] = 98.7m });
        Assert.Equal(3, h.Orders.Count);
        Assert.Equal(risk ? 66.666m : 10m, h.Orders[0].Quantity.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Sizing_honors_the_actual_margin_schedule(bool tiered)
    {
        using NodeHarness h = new(Perp());
        var account = Fund(h, 10000m);
        account.SetDefaultLeverage(tiered ? 20m : 50m);
        account.MarginModel = tiered
            ? new TieredMarginModel([new MarginTier(0m, .05m, .01m), new MarginTier(100000m, .25m, .02m)])
            : new TieredMarginModel([new MarginTier(0m, .02m, .01m)]);
        var order = h.Create("act.order", new { sizing = new { value = 10000m } });
        h.Eval(order, 1, new() { ["trigger"] = true });
        Assert.Equal(tiered ? 999.999m : 4975m, Assert.Single(h.Orders).Quantity.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Secondary_order_never_borrows_a_primary_price(bool hasPrice)
    {
        using NodeHarness primary = new();
        using NodeHarness h = new(Perp());
        if (hasPrice)
        {
            h.Store.AddBar(h.Candle(1, 2000m));
        }

        var order = h.Create("act.order", new { sizing = new { mode = "notional", value = 1000m } });
        h.Eval(order, 1, new() { ["trigger"] = true }, primary.Candle(1, 50000m));
        if (hasPrice)
        {
            Assert.Equal(0.5m, Assert.Single(h.Orders).Quantity.Value);
        }
        else
        {
            Assert.Empty(h.Orders);
        }
    }
}
