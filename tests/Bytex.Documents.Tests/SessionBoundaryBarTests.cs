using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: a time bar is stamped with its close by default, and so is every venue bar, so the bar stamped 00:00 is the
// one that traded from 23:59 to midnight. Session levels and the daily VWAP bands are about where price traded, so
// that bar belongs to the session it traded in - not as the opening bar of the next one, whose open, high and low
// would then carry the previous day's last minute.
public sealed class SessionBoundaryBarTests
{
    private static readonly UnixNanos Midnight = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 2, 0, 0, 0, TimeSpan.Zero));

    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "session-boundary",
          "name": "Session boundary",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "session", "type": "level.session", "params": { "boundary": "00:00" } },
            { "id": "bands", "type": "level.vwapBands", "params": { "k": 1, "period": 2 } },
            { "id": "never", "type": "cond.compare", "params": { "op": "gt", "value": 1000000000 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } } },
            { "id": "protect", "type": "risk.exit", "params": { "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": 1 } }, "target": { "unit": "r", "value": 2 } } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "session:bars" },
            { "from": "bars:bars", "to": "bands:bars" },
            { "from": "bars:close", "to": "never:a" },
            { "from": "never:out", "to": "buy:trigger" },
            { "from": "buy:position", "to": "protect:position" }
          ]
        }
        """;

    // One-minute bars stamped on their close, each flat at one price with a volume of 1: two before midnight, the
    // 23:59-00:00 bar stamped 00:00 at 110, and two after it at 200.
    private static readonly (long Minutes, decimal Price)[] Bars = [(-2, 100m), (-1, 100m), (0, 110m), (1, 200m), (2, 201m)];

    private static DocumentStrategy Run(int count)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        List<IData> data = new();
        foreach ((long minutes, decimal price) in Bars.Take(count))
        {
            UnixNanos ts = Midnight.AddNanos(minutes * UnixNanos.NanosPerMinute);
            Price p = instrument.MakePrice(price);
            data.Add(new Bar(series, p, p, p, p, instrument.MakeQuantity(1m), ts, ts));
        }

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "session-boundary" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT)],
        });
        engine.AddData(data);
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = DocumentJson.Deserialize(Document), StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return strategy;
    }

    private static decimal Value(DocumentStrategy strategy, string key) => Assert.IsType<decimal>(strategy.LastValues[key]);

    [Fact(Skip = "BUG: #849 - level.session and level.vwapBands start the new day with the bar that closes at the boundary")]
    public void The_bar_that_closes_on_the_boundary_stays_in_the_session_it_traded_in()
    {
        DocumentStrategy beforeMidnight = Run(3);
        Assert.Equal(100m, Value(beforeMidnight, "session:open"));
        Assert.Equal(110m, Value(beforeMidnight, "session:high"));
        Assert.Equal(3m, Value(beforeMidnight, "session:barsInSession"));

        DocumentStrategy afterMidnight = Run(4);
        Assert.Equal(200m, Value(afterMidnight, "session:open"));
        Assert.Equal(200m, Value(afterMidnight, "session:low"));
        Assert.Equal(1m, Value(afterMidnight, "session:barsInSession"));
        Assert.True((bool)afterMidnight.LastValues["session:sessionStart"]!);
    }

    [Fact(Skip = "BUG: #849 - level.session and level.vwapBands start the new day with the bar that closes at the boundary")]
    public void The_daily_vwap_of_the_bands_keeps_the_last_bar_of_the_day_out_of_the_next_day()
    {
        // Day 2 is the two bars after midnight alone: (200 + 201) / 2.
        DocumentStrategy strategy = Run(5);

        Assert.True((bool)strategy.LastValues["bands:ready"]!);
        Assert.Equal(200.5m, Value(strategy, "bands:vwap"));
    }
}
