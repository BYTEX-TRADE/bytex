using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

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
    [InlineData("forming")]
    [InlineData("bar")]
    [InlineData("trade")]
    [InlineData("quote")]
    public void Secondary_sizing_uses_the_latest_eligible_event_even_when_updates_arrive_out_of_order(string source)
    {
        using NodeHarness primary = new();
        using NodeHarness h = new(Perp());
        foreach (var candle in new[] { h.Candle(2, 2000m), h.Candle(1, 1000m), h.Candle(3, 4000m) })
        {
            var time = candle.EventTime;
            switch (source)
            {
                case "quote":
                    h.Store.AddQuoteTick(new QuoteTick(h.Market.Id, candle.Close, candle.Close, candle.Volume, candle.Volume, time, time));
                    break;
                case "trade":
                    h.Store.AddTradeTick(new TradeTick(h.Market.Id, candle.Close, candle.Volume, AggressorSide.Buyer,
                        new TradeId(time.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)), time, time));
                    break;
                default:
                    h.Store.AddBar(candle with { IsRevision = source == "forming" && candle.Close.Value == 4000m });
                    break;
            }
        }

        var order = h.Create("act.order", new { sizing = new { mode = "notional", value = 1000m } });
        h.Eval(order, 3, new() { ["trigger"] = true }, primary.Candle(source == "forming" ? 3 : 2, 50000m));

        var submitted = Assert.Single(h.Orders);
        Assert.Equal(2000m, submitted.InitEvent.SizingReferencePrice);
        Assert.Equal(0.5m, submitted.Quantity.Value);
    }

    [Theory]
    [InlineData(true, 2000)]
    [InlineData(false, 2500)]
    public void Equal_secondary_event_times_prefer_trades_then_quotes_then_bars(bool withTrade, decimal expected)
    {
        using NodeHarness primary = new();
        using NodeHarness h = new(Perp());
        var bar = h.Candle(2, 3000m);
        var time = bar.EventTime;
        h.Store.AddBar(bar);
        h.Store.AddQuoteTick(new QuoteTick(h.Market.Id, h.Market.MakePrice(2499m), h.Market.MakePrice(2501m),
            bar.Volume, bar.Volume, time, time));
        if (withTrade)
        {
            h.Store.AddTradeTick(new TradeTick(h.Market.Id, h.Market.MakePrice(2000m), bar.Volume,
                AggressorSide.Buyer, new TradeId("T"), time, time));
        }

        var order = h.Create("act.order", new { sizing = new { mode = "notional", value = 1000m } });
        h.Eval(order, 3, new() { ["trigger"] = true }, primary.Candle(3, 50000m));
        Assert.Equal(expected, Assert.Single(h.Orders).InitEvent.SizingReferencePrice);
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
