using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Documents.Tests;

public sealed class SizingBoundaryTests
{
    private static CryptoPerpetual Perp(bool inverse = false, bool integerLots = false) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol(inverse ? "BTCUSD" : "ETHUSDT"), Fixtures.Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = inverse ? Currencies.USD : Currencies.USDT,
        BaseCurrency = inverse ? Currencies.BTC : Currencies.ETH,
        IsInverse = inverse,
        PricePrecision = 1,
        SizePrecision = (byte)(integerLots ? 0 : 3),
        PriceIncrement = new Price(0.5m, 1),
        SizeIncrement = integerLots ? new Quantity(1m, 0) : new Quantity(0.001m, 3),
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

    [Fact]
    public void Issue2781_Sizing_uses_the_incremental_cost_of_crossing_a_margin_tier()
    {
        using NodeHarness h = new(Perp(integerLots: true));
        var account = Fund(h, 11m);
        account.SetDefaultLeverage(20m);
        account.MarginModel = new TieredMarginModel([new MarginTier(0m, .05m, .01m), new MarginTier(1000m, .25m, .02m)]);
        h.Open(8m, 100m);
        decimal Margin(decimal units) => account.CalculateInitialMargin(h.Market, h.Market.MakeQuantity(units), h.Market.MakePrice(100m)).Amount;
        Assert.True(Margin(2m) < 11m && Margin(9m) - Margin(8m) < 11m && Margin(10m) - Margin(8m) > 11m);
        var order = h.Create("act.order", new { side = "buy", onlyWhenFlat = false, sizing = new { value = 2m } });
        h.Eval(order, 1, new() { ["trigger"] = true });
        var submitted = Assert.Single(h.Orders);
        Assert.Equal(1m, submitted.Quantity.Value);
        h.Store.AddQuoteTick(new(h.Market.Id, h.Market.MakePrice(100), h.Market.MakePrice(100),
            h.Market.MakeQuantity(3), h.Market.MakeQuantity(3), default, default));
        var check = h.Policy.GetType().GetMethod("CheckOrder", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        Assert.Null(check.Invoke(h.Policy, [h.Market, submitted, null, null, null, false]));
        var oversize = h.OrderFactory.Market(h.Market.Id, OrderSide.Buy, h.Market.MakeQuantity(2));
        Assert.StartsWith("INSUFFICIENT_MARGIN", (string?)check.Invoke(h.Policy, [h.Market, oversize, null, null, null, false]));
    }

    [Theory]
    [InlineData("forming")]
    [InlineData("future")]
    [InlineData("trade")]
    [InlineData("quote")]
    public void Issue2979_Secondary_prices_skip_an_ineligible_head(string stream)
    {
        using NodeHarness primary = new();
        using NodeHarness h = new(Perp());
        foreach (var (minute, value) in new[] { (1, 2000m), (stream == "forming" ? 2 : 3, 4000m) })
        {
            var time = UnixNanos.FromSeconds(60 * minute);
            var price = h.Market.MakePrice(value);
            var size = h.Market.MakeQuantity(2);
            switch (stream)
            {
                case "quote":
                    h.Store.AddQuoteTick(new(h.Market.Id, price, price, size, size, time, time));
                    break;
                case "trade":
                    h.Store.AddTradeTick(new(h.Market.Id, price, size, AggressorSide.Buyer, new TradeId($"t{minute}"), time, time));
                    break;
                default:
                    h.Store.AddBar(h.Candle(minute, value) with { IsRevision = stream == "forming" && minute == 2 });
                    break;
            }
        }
        var order = h.Create("act.order", new { sizing = new { mode = "notional", value = 1000m } });
        h.Eval(order, 2, new() { ["trigger"] = true }, primary.Candle(2, 50000m));
        Assert.Equal(.5m, Assert.Single(h.Orders).Quantity.Value);
    }
}
