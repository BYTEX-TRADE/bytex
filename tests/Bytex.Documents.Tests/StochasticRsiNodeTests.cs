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
using Bytex.Indicators;

namespace Bytex.Documents.Tests;

public sealed class StochasticRsiNodeTests
{
    private const string DocumentText = """
        {
          "schemaVersion": "2.0",
          "id": "stochrsi-node",
          "name": "Stochastic RSI node",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [
            { "name": "rsiPeriod", "type": "int", "value": "2", "min": "1", "max": "100" },
            { "name": "stochPeriod", "type": "int", "value": "3", "min": "1", "max": "100" }
          ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "srsi", "type": "ind.stochrsi", "params": { "rsiPeriod": { "$param": "rsiPeriod" }, "stochasticPeriod": { "$param": "stochPeriod" } } },
            { "id": "oversold", "type": "cond.compare", "params": { "op": "lt", "value": "50" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "srsi:bars" },
            { "from": "srsi:value", "to": "oversold:a" },
            { "from": "oversold:out", "to": "buy:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    [Fact]
    public void Ind_stochrsi_descriptor_declares_parameters_and_percent_bounds()
    {
        NodeTypeDescriptor descriptor = NodeCatalog.Default.Find("ind.stochrsi")!;

        Assert.Equal(NodeKind.Indicator, descriptor.Kind);
        Assert.Equal("Stochastic RSI", descriptor.DisplayName);
        Assert.Equal("StochRSI {rsiPeriod}/{stochasticPeriod}", descriptor.FaceTemplate);
        Assert.Equal("14", descriptor.Param("rsiPeriod")!.Default);
        Assert.Equal("14", descriptor.Param("stochasticPeriod")!.Default);
        Assert.NotNull(descriptor.Param("priceType"));

        PortSpec value = descriptor.Output("value")!;
        Assert.Equal(ValueKind.Series, value.Kind);
        Assert.Equal(PortUnit.Percent, value.Unit);
        Assert.Equal(0m, value.Min);
        Assert.Equal(100m, value.Max);
        Assert.Equal(ValueKind.Bool, descriptor.Output("ready")!.Kind);
    }

    [Fact]
    public void Ind_stochrsi_runs_in_a_document_and_matches_the_engine_indicator()
    {
        StrategyDocument doc = DocumentJson.Deserialize(DocumentText);
        ValidationReport report = new DocumentValidator().Validate(doc);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.ToString())));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];
        List<Bar> bars = new(closes.Length);
        UnixNanos ts = new(1_700_000_000_000_000_000L);
        for (int i = 0; i < closes.Length; i++)
        {
            ts = ts.AddNanos(series.Spec.IntervalNanos);
            Price p = instrument.MakePrice(closes[i]);
            bars.Add(new Bar(series, p, p, p, p, instrument.MakeQuantity(10m), ts, ts));
        }

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "stochrsi-doc" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(bars.Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig
        {
            Document = doc,
            StrategyId = new StrategyId("StochRsiDoc-001"),
        });
        engine.AddStrategy(strategy);
        engine.Run();

        StochasticRelativeStrengthIndex reference = new(rsiPeriod: 2, stochasticPeriod: 3);
        foreach (decimal c in closes)
        {
            reference.UpdateRaw(c);
        }

        Assert.True(Assert.IsType<bool>(strategy.LastValues["srsi:ready"]));
        decimal docValue = Assert.IsType<decimal>(strategy.LastValues["srsi:value"]);
        Assert.Equal(reference.Value, docValue);
        Assert.True(Math.Abs(docValue - 300m / 7m) <= 0.000000000000000001m);
        Assert.Equal(6, Assert.Single(strategy.Warmup).Needed);
    }

    [Fact]
    public void Ind_stochrsi_respects_warmup_history_and_parameter_overrides()
    {
        StrategyDocument doc = DocumentJson.Deserialize(DocumentText);
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        IReadOnlyList<Bar> bars = Fixtures.RandomWalkBars(instrument, series, 60);

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "stochrsi-warmup" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(new IData[] { bars[59] });
        DocumentStrategy strategy = new(new DocumentStrategyConfig
        {
            Document = doc,
            StrategyId = new StrategyId("StochRsiWarmup-001"),
            ParameterOverrides = new Dictionary<string, decimal>
            {
                ["rsiPeriod"] = 5m,
                ["stochPeriod"] = 7m,
            },
            WarmupHistory = bars.Take(59).ToList(),
        });
        engine.AddStrategy(strategy);
        engine.Run();

        WarmupState warmup = Assert.Single(strategy.Warmup);
        Assert.Equal(13, warmup.Needed);
        Assert.True(strategy.IsWarmedUp);
        Assert.True(Assert.IsType<bool>(strategy.LastValues["srsi:ready"]));
        decimal docValue = Assert.IsType<decimal>(strategy.LastValues["srsi:value"]);
        Assert.InRange(docValue, 0m, 100m);

        // Replaying the exact same history + live bar through the raw indicator reproduces the document output bit-for-bit.
        StochasticRelativeStrengthIndex direct = new(rsiPeriod: 5, stochasticPeriod: 7);
        int fromHistory = warmup.FromHistory;
        for (int i = 59 - fromHistory; i < 60; i++)
        {
            direct.Update(bars[i]);
        }

        Assert.Equal(direct.Value, docValue);
    }
}
