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

// Why: cond.holdFor is "true once the input has been true for N consecutive bars". A node in a phase that is not active
// is skipped, so a count kept from the last time the phase was active joins bars that were never consecutive - and the
// shipped support-bounce example bought on the bar after a close below the support it had to hold above for three bars.
public sealed class HoldForPhaseTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "hold-for-phase",
          "name": "Buys after three bars above a price",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "above", "type": "cond.compare", "params": { "op": "gt", "value": "100" } },
            { "id": "below", "type": "cond.compare", "params": { "op": "lt", "value": "100" } },
            { "id": "held", "type": "cond.holdFor", "params": { "bars": 3 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.1" }, "onlyWhenFlat": true } },
            { "id": "closer", "type": "act.close" }
          ],
          "edges": [
            { "from": "bars:close", "to": "above:a" },
            { "from": "bars:close", "to": "below:a" },
            { "from": "above:out", "to": "held:in" },
            { "from": "held:out", "to": "buy:trigger" },
            { "from": "below:out", "to": "closer:trigger" }
          ],
          "phases": [
            { "id": "entry", "name": "Entry", "nodes": [ "above", "held" ], "initial": true },
            { "id": "manage", "name": "In position", "nodes": [] }
          ],
          "transitions": [
            { "from": "entry", "to": "manage", "on": "buy:filled" },
            { "from": "manage", "to": "entry", "on": "closer:done" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    [Fact]
    public void A_hold_counts_only_the_bars_since_its_phase_was_entered()
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        Assert.True(new DocumentValidator().Validate(document).IsValid);
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);

        // Three closes above 100 buy on the third. The fourth is below and closes it. Three more are needed after that.
        decimal[] closes = [101m, 101m, 101m, 99m, 101m, 101m, 101m, 101m];
        UnixNanos start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        List<Bar> bars = [.. closes.Select((close, i) =>
        {
            Price p = instrument.MakePrice(close);
            UnixNanos ts = start.AddNanos((i + 1) * UnixNanos.NanosPerMinute);
            return new Bar(series, p, p, p, p, instrument.MakeQuantity(10m), ts, ts);
        })];

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "hold-for-phase" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT)],
        });
        engine.AddData(bars.Cast<IData>());
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Hold-001") }));
        engine.Run();

        Assert.Equal([bars[2].EventTime, bars[6].EventTime], engine.GetResult().Positions.Select(p => p.TsOpened));
    }

    [Fact]
    public void The_support_bounce_example_buys_only_after_three_closes_above_the_support()
    {
        const int lookback = 40;
        const int holdBars = 3;
        Instrument instrument = Fixtures.BtcUsdt();
        IReadOnlyList<Bar> bars = Fixtures.RandomWalkBars(instrument, Fixtures.MinuteBars(instrument), 3000);
        Dictionary<UnixNanos, int> at = bars.Select((bar, i) => (bar.EventTime, i)).ToDictionary(x => x.EventTime, x => x.i);

        // The support as the document defines it: the lowest low of the forty bars before this one.
        bool Above(int i) => bars[i].Close.Value > bars.Skip(i - lookback).Take(lookback).Min(b => b.Low.Value);

        (BacktestResult result, _) = Fixtures.RunBacktest(Fixtures.Example("support-bounce"), bars.Count);

        Assert.NotEmpty(result.Positions);
        Assert.All(result.Positions, p => Assert.All(Enumerable.Range(0, holdBars), back => Assert.True(Above(at[p.TsOpened] - back), $"bought at {p.TsOpened}, {back} bar(s) after a close below the support")));
    }
}
