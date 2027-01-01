using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: the time-in-force parameter says a market order ignores "day" and is sent good till cancelled. A bracket whose
// entry is a market order sent it as a day order, which venues refuse, and its stop and target expired at the end of
// the trading day with the position still open.
public sealed class BracketDayMarketEntryTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "bracket-day-market-entry",
          "name": "Bracket with a day market entry",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "clock", "type": "flow.timer", "params": { "everyBars": 100, "fireImmediately": true } },
            { "id": "stop", "type": "level.pinned", "params": { "price": "90" } },
            { "id": "target", "type": "level.pinned", "params": { "price": "110" } },
            { "id": "buy", "type": "act.bracket", "params": { "side": "buy", "tif": "day", "sizing": { "mode": "fixed", "value": "1" } } }
          ],
          "edges": [
            { "from": "clock:tick", "to": "buy:trigger" },
            { "from": "stop:price", "to": "buy:stop" },
            { "from": "target:price", "to": "buy:target" }
          ]
        }
        """;

    [Fact]
    public void A_market_entry_and_its_exits_are_sent_good_till_cancelled()
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));

        Instrument instrument = Fixtures.BtcUsdt();
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "bracket-day" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });
        CandleSeries minutes = Fixtures.MinuteBars(instrument);
        // Two bars before midnight UTC and two after it: the venue's day ends in between.
        engine.AddData(new[] { -120L, -60L, 60L, 120L }.Select(second => (IData)Frame(minutes, instrument, second)).ToArray());
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") }));

        engine.Run(streaming: true);

        IReadOnlyList<Order> orders = engine.Cache.Orders();
        Assert.Equal(3, orders.Count);
        Assert.All(orders, o => Assert.Equal(TimeInForce.Gtc, o.TimeInForce));
        Assert.Single(engine.Cache.PositionsOpen());
        Assert.Equal(2, orders.Count(o => o.IsOpen));
        engine.End();
    }

    private static Bar Frame(CandleSeries minutes, Instrument instrument, long fromMidnight)
    {
        // 2025-01-02T00:00:00Z
        UnixNanos ts = new(1_735_776_000_000_000_000L + fromMidnight * 1_000_000_000L);
        return new(minutes, instrument.MakePrice(100m), instrument.MakePrice(100m), instrument.MakePrice(100m), instrument.MakePrice(100m),
            instrument.MakeQuantity(10m), ts, ts);
    }
}
