using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: act.ladder is "the total size split across" its levels. Each level used to be the total over the level count,
// rounded down to the size step, and what the rounding left over was never sent: on a contract that trades in steps of
// 0.001, a ladder of four for 0.007 bought 0.004 and said nothing about the rest.
public sealed class LadderNodeTests
{
    // Trades in steps of 0.001, as the large perpetual contracts do.
    private static readonly CryptoPerpetual Perp = new(new InstrumentSpec
    {
        Id = Fixtures.BtcUsdt().Id,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MinQuantity = new Quantity(0.001m, 3),
        MarginInit = 0.1m,
        MarginMaint = 0.05m,
    });

    private static string Document(string side, string total, int levels) => $$"""
        {
          "schemaVersion": "2.0",
          "id": "ladder",
          "name": "Ladder into a position",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "start", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
            { "id": "once", "type": "cond.once" },
            { "id": "from", "type": "level.pinned", "params": { "price": "{{(side == "buy" ? "49800" : "50200")}}" } },
            { "id": "to", "type": "level.pinned", "params": { "price": "{{(side == "buy" ? "49500" : "50500")}}" } },
            { "id": "ladder", "type": "act.ladder", "params": { "side": "{{side}}", "levels": {{levels}}, "sizing": { "mode": "fixed", "value": "{{total}}" } } }
          ],
          "edges": [
            { "from": "bars:close", "to": "start:a" },
            { "from": "start:out", "to": "once:in" },
            { "from": "once:out", "to": "ladder:trigger" },
            { "from": "from:price", "to": "ladder:from" },
            { "from": "to:price", "to": "ladder:to" }
          ]
        }
        """;

    /// <summary>Runs the ladder over a market that trades through every one of its levels.</summary>
    private static (IReadOnlyList<Order> Orders, Position Position) Run(string side, string total, int levels)
    {
        StrategyDocument document = DocumentJson.Deserialize(Document(side, total, levels));
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "ladder" });
        engine.AddInstrument(Perp);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });

        CandleSeries series = Fixtures.MinuteBars(Perp);
        decimal beyond = side == "buy" ? 49_400m : 50_600m;
        engine.AddData(new[] { 50_000m, 50_000m, beyond, beyond }.Select((close, i) =>
        {
            UnixNanos time = UnixNanos.FromSeconds(60L * (i + 1));
            return (IData)new Bar(series, Perp.MakePrice(close), Perp.MakePrice(close), Perp.MakePrice(close), Perp.MakePrice(close),
                Perp.MakeQuantity(100m), time, time);
        }));
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") }));
        engine.Run();

        return (engine.TradingRuntime.Cache.Orders().ToList(), Assert.Single(engine.TradingRuntime.Cache.Positions()));
    }

    [Theory]
    [InlineData("buy", "0.007", 4)]
    [InlineData("buy", "0.010", 4)]
    [InlineData("sell", "0.010", 3)]
    [InlineData("sell", "0.012", 4)]
    public void The_levels_add_up_to_the_size_the_ladder_was_given(string side, string total, int levels)
    {
        decimal size = decimal.Parse(total, CultureInfo.InvariantCulture);
        (IReadOnlyList<Order> orders, Position position) = Run(side, total, levels);

        Assert.Equal(levels, orders.Count);
        Assert.Equal(size, orders.Sum(o => o.Quantity.Value));
        Assert.Equal(side == "buy" ? size : -size, position.SignedQuantity);

        // Split evenly as far as the size step allows: no level is more than one step larger than another.
        Assert.InRange(orders.Max(o => o.Quantity.Value) - orders.Min(o => o.Quantity.Value), 0m, Perp.SizeIncrement.Value);
    }
}
