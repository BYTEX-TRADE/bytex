using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Issue #1156: cond.pattern.engulfing required strict inequality on both sides of the body (cHi > pHi && cLo < pLo),
// which can never match on continuous bars where bar[i].Open == bar[i-1].Close, and treated a doji previous bar
// asymmetrically via BarMath.IsUp.
public sealed class EngulfingNodeTests
{
    private static StrategyDocument SingleEngulfingDocument(string direction, bool withCooldown = false)
    {
        string json = withCooldown
            ? $$"""
              {
                "schemaVersion": "2.0",
                "id": "engulfing-test",
                "name": "Engulfing test",
                "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
                "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
                "nodes": [
                  { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                  { "id": "eng", "type": "cond.pattern.engulfing", "params": { "direction": "{{direction}}" } },
                  { "id": "cooldown", "type": "risk.cooldown", "params": { "bars": "1", "afterAnyClose": true } },
                  { "id": "setup", "type": "cond.all", "params": {} },
                  { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.05" }, "onlyWhenFlat": true } }
                ],
                "edges": [
                  { "from": "bars:bars", "to": "eng:bars" },
                  { "from": "eng:out", "to": "setup:a" },
                  { "from": "cooldown:ok", "to": "setup:b" },
                  { "from": "setup:out", "to": "buy:trigger" }
                ],
                "repeat": { "enabled": true }
              }
              """
            : $$"""
              {
                "schemaVersion": "2.0",
                "id": "engulfing-test",
                "name": "Engulfing test",
                "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
                "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
                "nodes": [
                  { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                  { "id": "eng", "type": "cond.pattern.engulfing", "params": { "direction": "{{direction}}" } },
                  { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.05" }, "onlyWhenFlat": true } }
                ],
                "edges": [
                  { "from": "bars:bars", "to": "eng:bars" },
                  { "from": "eng:out", "to": "buy:trigger" }
                ],
                "repeat": { "enabled": true }
              }
              """;

        StrategyDocument document = DocumentJson.Deserialize(json);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));
        return document;
    }

    private static (BacktestResult Result, DocumentStrategy Strategy) RunCustomBars(
        StrategyDocument document,
        params (decimal Open, decimal High, decimal Low, decimal Close)[] ohlc)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries candleSeries = Fixtures.MinuteBars(instrument);
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        long step = candleSeries.Spec.IntervalNanos;

        List<IData> bars = new(ohlc.Length);
        foreach ((decimal open, decimal high, decimal low, decimal close) in ohlc)
        {
            ts = ts.AddNanos(step);
            bars.Add(new Bar(
                candleSeries,
                instrument.MakePrice(open),
                instrument.MakePrice(high),
                instrument.MakePrice(low),
                instrument.MakePrice(close),
                instrument.MakeQuantity(1m),
                ts,
                ts));
        }

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "engulfing-unit" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(bars);
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return (engine.GetResult(), strategy);
    }

    [Fact]
    public void Bullish_engulfing_on_continuous_bars_triggers_order()
    {
        StrategyDocument document = SingleEngulfingDocument("bullish");

        // Down bar 100 -> 99 followed cleanly without a gap by up bar 99 -> 101.
        (BacktestResult result, DocumentStrategy strategy) = RunCustomBars(
            document,
            (100m, 100.5m, 98.5m, 99m),
            (99m, 101.5m, 98.5m, 101m),
            (101m, 101.5m, 100.5m, 101m));

        Assert.Equal(1, result.TotalOrders);
        Assert.True(strategy.LastValues.ContainsKey("eng:out"));
    }

    [Fact]
    public void Bearish_engulfing_on_continuous_bars_triggers_order()
    {
        StrategyDocument document = SingleEngulfingDocument("bearish");

        // Up bar 99 -> 100 followed cleanly without a gap by down bar 100 -> 98.
        (BacktestResult result, _) = RunCustomBars(
            document,
            (99m, 100.5m, 98.5m, 100m),
            (100m, 100.5m, 97.5m, 98m),
            (98m, 98.5m, 97.5m, 98m));

        Assert.Equal(1, result.TotalOrders);
    }

    [Theory]
    [InlineData("either", 100, 99, 99, 101)]
    [InlineData("either", 99, 100, 100, 98)]
    [InlineData("bullish", 100, 99, 98, 101)]
    [InlineData("bearish", 99, 100, 101, 98)]
    public void Engulfing_handles_either_mode_and_gapped_bars(
        string direction, decimal pOpen, decimal pClose, decimal cOpen, decimal cClose)
    {
        StrategyDocument document = SingleEngulfingDocument(direction);

        (BacktestResult result, _) = RunCustomBars(
            document,
            (pOpen, Math.Max(pOpen, pClose) + 0.5m, Math.Min(pOpen, pClose) - 0.5m, pClose),
            (cOpen, Math.Max(cOpen, cClose) + 0.5m, Math.Min(cOpen, cClose) - 0.5m, cClose),
            (cClose, cClose + 0.5m, cClose - 0.5m, cClose));

        Assert.Equal(1, result.TotalOrders);
    }

    [Theory]
    [InlineData("bullish", 100, 99, 99, 100)]  // equal opposite bodies do not strictly engulf
    [InlineData("bearish", 99, 100, 100, 99)]  // equal opposite bodies do not strictly engulf
    [InlineData("bullish", 99, 100, 100, 102)] // same direction (both up)
    [InlineData("bearish", 100, 99, 99, 97)]   // same direction (both down)
    [InlineData("bullish", 100, 98, 99, 101)]  // partial coverage: cLo (99) > pLo (98)
    [InlineData("bullish", 100, 100, 99, 101)] // previous bar is a doji, not a down bar
    [InlineData("bearish", 100, 100, 101, 98)] // previous bar is a doji, not an up bar
    [InlineData("bullish", 100, 99, 99.5, 99.5)] // current bar is a doji
    public void Non_engulfing_and_doji_sequences_do_not_trigger_order(
        string direction, decimal pOpen, decimal pClose, decimal cOpen, decimal cClose)
    {
        StrategyDocument document = SingleEngulfingDocument(direction);

        (BacktestResult result, DocumentStrategy strategy) = RunCustomBars(
            document,
            (pOpen, Math.Max(pOpen, pClose) + 0.5m, Math.Min(pOpen, pClose) - 0.5m, pClose),
            (cOpen, Math.Max(cOpen, cClose) + 0.5m, Math.Min(cOpen, cClose) - 0.5m, cClose),
            (cClose, cClose, cClose, cClose));

        Assert.Equal(0, result.TotalOrders);
        Assert.Equal(false, strategy.LastValues["eng:out"]);
    }

    [Fact]
    public void Reproduction_graph_fires_on_5000_bar_random_walk_catalog()
    {
        StrategyDocument document = SingleEngulfingDocument("bullish", withCooldown: true);

        (BacktestResult result, _) = Fixtures.RunBacktest(document, bars: 5000);

        Assert.True(result.TotalOrders > 0, "Expected bullish engulfing + cooldown graph to trade over 5,000 random-walk bars");
        Assert.True(result.TotalPositions > 0, "Expected at least one opened position over 5,000 random-walk bars");
    }
}
