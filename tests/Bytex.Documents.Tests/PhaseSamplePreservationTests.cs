using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Reproduces the bug where DocumentStrategy.EnterPhase unconditionally cleared PlannedNode.Sample
// for every node leaving a phase (including non-IPhaseAware bar-sampling nodes: ind.slope,
// ind.zscore, and cond.pattern.divergence) while retaining PlannedNode.LastSample.
//
// When the strategy leaves a phase and returns to it before the next close of the node's source
// candle series (for example on a multi-timeframe slower series or an intra-bar tick frame),
// sample == node.LastSample stays true while node.Sample is empty, causing the node's outputs
// to vanish silently until the next source bar closes.
public sealed class PhaseSamplePreservationTests
{
    private static readonly UnixNanos Start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private const long Minute = 60_000_000_000L;

    private static Bar MakeBar(Instrument instrument, CandleSeries series, int minute, decimal close)
    {
        UnixNanos ts = Start.AddNanos(minute * Minute);
        return new Bar(series, instrument.MakePrice(close), instrument.MakePrice(close + 1m), instrument.MakePrice(close - 1m),
            instrument.MakePrice(close), instrument.MakeQuantity(10m), ts, ts);
    }

    private static DocumentStrategy Run(StrategyDocument document, IEnumerable<IData> data)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "phase-sample" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(data);
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") }, NodeCatalog.Default);
        engine.AddStrategy(strategy);
        engine.Run();
        return strategy;
    }

    [Fact]
    public void Slower_series_slope_and_zscore_keep_their_bar_sample_after_a_phase_round_trip()
    {
        // Primary series: 1m bars. Slower series: 5m bars feeding ind.slope (lookback 2) and ind.zscore (period 3)
        // inside the "entry" phase.
        // At minute 15 (third 5m bar closes), slope = +10 and zscore is ready; entry buys and transitions entry -> manage.
        // At minute 16, close triggers and transitions manage -> entry.
        // At minute 17 (still within the minute-15 5m bar), slope and zscore must still publish their minute-15 values.
        StrategyDocument document = DocumentJson.Deserialize("""
        {
          "schemaVersion": "2.0",
          "id": "phase-sample-slower",
          "name": "Phase sample slower series",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [
            { "ref": "fast", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" },
            { "ref": "slow", "instrument": "primary", "step": 5, "aggregation": "minute", "priceType": "last", "source": "provider" }
          ],
          "nodes": [
            { "id": "fastBars", "type": "data.bars", "params": { "candleSeries": "fast" } },
            { "id": "slowBars", "type": "data.bars", "params": { "candleSeries": "slow" } },
            { "id": "slope", "type": "ind.slope", "params": { "lookback": 2, "percent": false } },
            { "id": "zscore", "type": "ind.zscore", "params": { "period": 3 } },
            { "id": "slopePos", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
            { "id": "once", "type": "cond.once", "params": { "resetOnPhaseEntry": false } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } },
            { "id": "exitTrigger", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
            { "id": "close", "type": "act.close" }
          ],
          "edges": [
            { "from": "slowBars:close", "to": "slope:value" },
            { "from": "slowBars:close", "to": "zscore:value" },
            { "from": "slope:value", "to": "slopePos:a" },
            { "from": "slopePos:out", "to": "once:in" },
            { "from": "once:out", "to": "buy:trigger" },
            { "from": "fastBars:close", "to": "exitTrigger:a" },
            { "from": "exitTrigger:out", "to": "close:trigger" }
          ],
          "phases": [
            { "id": "entry", "name": "Entry", "nodes": ["slope", "zscore", "slopePos", "once", "buy"], "initial": true },
            { "id": "manage", "name": "Manage", "nodes": ["exitTrigger", "close"] }
          ],
          "transitions": [
            { "from": "entry", "to": "manage", "on": "buy:filled" },
            { "from": "manage", "to": "entry", "on": "close:filled" }
          ],
          "repeat": { "enabled": true }
        }
        """);

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries fastSeries = DocumentValidator.ToCandleSeries(document.CandleSeriesDefinitions[0], instrument.Id);
        CandleSeries slowSeries = DocumentValidator.ToCandleSeries(document.CandleSeriesDefinitions[1], instrument.Id);

        List<IData> data = [];
        for (int minute = 1; minute <= 17; minute++)
        {
            if (minute % 5 == 0)
            {
                // 5m closes at minutes 5, 10, 15 are 100, 110, 120 -> slope over lookback 2 is (120 - 100) / 2 = 10.
                data.Add(MakeBar(instrument, slowSeries, minute, 90m + (2m * minute)));
            }

            data.Add(MakeBar(instrument, fastSeries, minute, 200m));
        }

        DocumentStrategy strategy = Run(document, data);

        // By minute 17 we must have returned to "entry" after buying at minute 15 and closing at minute 16.
        Assert.Equal("entry", strategy.CurrentPhase);
        Assert.True(strategy.LastValues.ContainsKey("slope:value"), "slope:value vanished after phase round-trip before the next 5m close");
        Assert.Equal(10m, strategy.LastValues["slope:value"]);
        Assert.Equal(true, strategy.LastValues["slope:ready"]);
        Assert.True(strategy.LastValues.ContainsKey("zscore:value"), "zscore:value vanished after phase round-trip before the next 5m close");
        Assert.Equal(true, strategy.LastValues["zscore:ready"]);
    }

    [Fact]
    public void Phase_aware_holdFor_still_clears_its_cached_sample_on_phase_exit()
    {
        // Guard against regressing IPhaseAware cleanup: cond.holdFor resets its counter on phase exit,
        // so returning to the phase before the next slower close must NOT replay the old true output.
        StrategyDocument document = DocumentJson.Deserialize("""
        {
          "schemaVersion": "2.0",
          "id": "phase-sample-holdfor",
          "name": "Phase sample holdFor",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [
            { "ref": "fast", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" },
            { "ref": "slow", "instrument": "primary", "step": 5, "aggregation": "minute", "priceType": "last", "source": "provider" }
          ],
          "nodes": [
            { "id": "fastBars", "type": "data.bars", "params": { "candleSeries": "fast" } },
            { "id": "slowBars", "type": "data.bars", "params": { "candleSeries": "slow" } },
            { "id": "positive", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
            { "id": "hold", "type": "cond.holdFor", "params": { "bars": 1 } },
            { "id": "once", "type": "cond.once", "params": { "resetOnPhaseEntry": false } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } },
            { "id": "exitTrigger", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
            { "id": "close", "type": "act.close" }
          ],
          "edges": [
            { "from": "slowBars:close", "to": "positive:a" },
            { "from": "positive:out", "to": "hold:in" },
            { "from": "hold:out", "to": "once:in" },
            { "from": "once:out", "to": "buy:trigger" },
            { "from": "fastBars:close", "to": "exitTrigger:a" },
            { "from": "exitTrigger:out", "to": "close:trigger" }
          ],
          "phases": [
            { "id": "entry", "name": "Entry", "nodes": ["positive", "hold", "once", "buy"], "initial": true },
            { "id": "manage", "name": "Manage", "nodes": ["exitTrigger", "close"] }
          ],
          "transitions": [
            { "from": "entry", "to": "manage", "on": "buy:filled" },
            { "from": "manage", "to": "entry", "on": "close:filled" }
          ],
          "repeat": { "enabled": true }
        }
        """);

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries fastSeries = DocumentValidator.ToCandleSeries(document.CandleSeriesDefinitions[0], instrument.Id);
        CandleSeries slowSeries = DocumentValidator.ToCandleSeries(document.CandleSeriesDefinitions[1], instrument.Id);

        List<IData> data = [];
        for (int minute = 1; minute <= 7; minute++)
        {
            if (minute % 5 == 0)
            {
                data.Add(MakeBar(instrument, slowSeries, minute, 100m));
            }

            data.Add(MakeBar(instrument, fastSeries, minute, 200m));
        }

        DocumentStrategy strategy = Run(document, data);

        Assert.Equal("entry", strategy.CurrentPhase);
        Assert.False(strategy.LastValues.TryGetValue("hold:out", out object? outVal) && outVal is true);
    }
}
