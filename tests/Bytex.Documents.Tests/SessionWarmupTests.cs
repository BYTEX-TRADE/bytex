using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: level.session, level.vwapBands and ind.vwap are anchored to the day, not to a number of bars. A node started in
// the middle of the day has to be given the day so far, or it calls the first live bar the session open.
public sealed class SessionWarmupTests
{
    private static string Document(string nodeType) => $$"""
        {
          "schemaVersion": "2.0",
          "id": "session-warmup",
          "name": "Session warm-up",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "node", "type": "{{nodeType}}" },
            { "id": "never", "type": "cond.compare", "params": { "op": "lt", "value": 0 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.05 } } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "node:bars" },
            { "from": "bars:close", "to": "never:a" },
            { "from": "never:out", "to": "buy:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    [Theory]
    [InlineData("level.session", "open")]
    [InlineData("level.session", "high")]
    [InlineData("level.session", "low")]
    [InlineData("level.session", "barsInSession")]
    [InlineData("level.vwapBands", "vwap")]
    [InlineData("ind.vwap", "value")]
    public void A_start_in_the_middle_of_the_day_reads_the_whole_day_so_far(string nodeType, string port)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        // One-minute bars from midnight; the late start is at 10:00 UTC.
        IReadOnlyList<Bar> bars = Fixtures.RandomWalkBars(instrument, Fixtures.MinuteBars(instrument), 900);

        // The simulated data client reads a history request's end against a bar's close time, where a venue reads its open
        // time, so the late starter is never handed the bar that closed last before it. The reference does without it too.
        DocumentStrategy wholeDay = Run(instrument, nodeType, bars.Where((_, i) => i != 599).ToList(), TradingEnvironment.Backtest, null);
        DocumentStrategy lateStart = Run(instrument, nodeType, bars, TradingEnvironment.Sandbox, bars[600].EventTime);

        Assert.Equal(wholeDay.LastFrame!.Values["node:" + port], lateStart.LastFrame!.Values["node:" + port]);
    }

    private static DocumentStrategy Run(Instrument instrument, string nodeType, IReadOnlyList<Bar> bars, TradingEnvironment environment, UnixNanos? start)
    {
        StrategyDocument document = DocumentJson.Deserialize(Document(nodeType));
        var validation = new DocumentValidator().Validate(document);
        Assert.True(validation.IsValid, string.Join("; ", validation.Blocks.Select(e => e.ToString())));
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "session-warmup" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig { Venue = Fixtures.Sim, AccountType = AccountType.Cash, StartingBalances = [new Money(1_000_000m, Currencies.USDT)] });
        engine.AddData(bars.Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001"), Environment = environment });
        engine.AddStrategy(strategy);
        engine.Run(start);
        Assert.Empty(engine.GetResult().FaultedStrategies);
        return strategy;
    }
}
