using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: an equity has no base currency, so a sell of held shares on a cash account was sized against the free
// quote balance and an exit after an entry that spent the cash sold only a fraction of the position.
public sealed class EquitySellSizingTests
{
    private static Equity Share() => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("AAPL"), Fixtures.Sim),
        AssetClass = AssetClass.Equity,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USD,
        PricePrecision = 2,
        SizePrecision = 0,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(1m, 0),
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_sell_of_held_shares_is_not_capped_by_the_free_cash(bool reduceOnly)
    {
        string document = $$"""
            {
              "schemaVersion": "2.0",
              "id": "equity-exit",
              "name": "Buy then sell the shares",
              "instruments": [ { "ref": "primary", "marketKey": "{{Share().Id}}" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "cheap", "type": "cond.compare", "params": { "op": "lt", "value": "105" } },
                { "id": "dear", "type": "cond.compare", "params": { "op": "gt", "value": "105" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "onlyWhenFlat": true, "sizing": { "mode": "fixed", "value": 90 } } },
                { "id": "sell", "type": "act.order", "params": { "side": "sell", "orderType": "market", "onlyWhenFlat": false, "reduceOnly": {{(reduceOnly ? "true" : "false")}}, "sizing": { "mode": "fixed", "value": 90 } } }
              ],
              "edges": [
                { "from": "bars:close", "to": "cheap:a" },
                { "from": "bars:close", "to": "dear:a" },
                { "from": "cheap:out", "to": "buy:trigger" },
                { "from": "dear:out", "to": "sell:trigger" }
              ]
            }
            """;

        Equity share = Share();
        CandleSeries series = Fixtures.MinuteBars(share);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "equity-exit" });
        engine.AddInstrument(share);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(10_000m, Currencies.USD)],
        });
        engine.AddData(new[] { 100m, 100m, 110m, 110m }.Select((price, minute) =>
        {
            UnixNanos time = UnixNanos.FromSeconds(60L * (minute + 1));
            Price at = share.MakePrice(price);
            return (IData)new Bar(series, at, at, at, at, share.MakeQuantity(1_000m), time, time);
        }));
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig { Document = DocumentJson.Deserialize(document), StrategyId = new StrategyId("Doc-001") }));
        engine.Run();

        // 90 shares bought at 100 leave 1,000 USD free; selling all 90 at 110 closes the position.
        Position position = Assert.Single(engine.TradingRuntime.Cache.Positions());
        Assert.True(position.IsClosed, $"{position.Quantity} shares were left open");
        Assert.Equal(new Money(900m, Currencies.USD), position.RealizedPnl);
    }

    private static NodeHarness CashHarness(decimal heldShares, IReadOnlyList<SecurityBalance>? reported = null)
    {
        NodeHarness h = new(Share());
        h.Store.AddAccount(new CashAccount(new AccountState(new AccountId("SIM-001"), AccountType.Cash, null, true,
            [AccountBalance.Of(new Money(1_000m, Currencies.USD), Money.Zero(Currencies.USD))], [],
            new Dictionary<string, string>(StringComparer.Ordinal), Guid.NewGuid(), default, default) { Securities = reported }));
        if (heldShares > 0m)
        {
            h.Open(heldShares, 100m);
        }

        return h;
    }

    [Theory]
    [InlineData(40, 40)]
    [InlineData(500, 100)]
    public void A_sell_on_a_cash_account_takes_at_most_the_shares_held(int asked, int expected)
    {
        using NodeHarness h = CashHarness(100m);
        var order = h.Create("act.order", new { side = "sell", onlyWhenFlat = false, sizing = new { value = asked } });
        h.Eval(order, 1, new() { ["trigger"] = true });
        Assert.Equal(expected, Assert.Single(h.Orders).Quantity.Value);
    }

    [Fact]
    public void A_sell_on_a_cash_account_holding_no_shares_is_not_sent()
    {
        using NodeHarness h = CashHarness(0m);
        var order = h.Create("act.order", new { side = "sell", onlyWhenFlat = false, sizing = new { value = 5 } });
        h.Eval(order, 1, new() { ["trigger"] = true });
        Assert.Empty(h.Orders);
    }

    [Fact]
    public void Shares_the_account_reports_can_be_sold_without_a_recorded_position()
    {
        using NodeHarness h = CashHarness(0m, [new SecurityBalance(Share().Id, 100m, 30m)]);
        var order = h.Create("act.order", new { side = "sell", onlyWhenFlat = false, sizing = new { value = 500m } });
        h.Eval(order, 1, new() { ["trigger"] = true });
        Assert.Equal(70m, Assert.Single(h.Orders).Quantity.Value);
    }

    [Fact]
    public void A_ladder_selling_held_shares_spreads_them_over_its_rungs()
    {
        using NodeHarness h = CashHarness(100m);
        var ladder = h.Create("act.ladder", new { side = "sell", levels = 2, sizing = new { value = 100m } }, ["from", "to"]);
        h.Eval(ladder, 1, new() { ["trigger"] = true, ["from"] = 101m, ["to"] = 103m });
        Assert.Equal(new[] { 50m, 50m }, h.Orders.Select(order => order.Quantity.Value));
    }
}
