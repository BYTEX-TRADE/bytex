using System.Globalization;
using System.Text.Json.Nodes;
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

public sealed class CmfNodeTests
{
    private static string DocumentJsonWithPeriod(int period) =>
        $$"""
        {
          "schemaVersion": "2.0",
          "id": "cmf-node-test",
          "name": "CMF node parity",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "cmf",  "type": "ind.cmf",   "params": { "period": {{period}} } },
            { "id": "gt",   "type": "cond.compare", "params": { "op": "gt", "value": "0.1" } },
            { "id": "buy",  "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "cmf:bars" },
            { "from": "cmf:value", "to": "gt:a" },
            { "from": "gt:out",    "to": "buy:trigger" }
          ]
        }
        """;

    [Fact]
    public void Catalog_and_schema_expose_ind_cmf_with_ratio_bounds_and_default_period()
    {
        NodeTypeDescriptor descriptor = Assert.Single(NodeCatalog.Default.Types, t => t.Type == "ind.cmf");
        Assert.Equal(NodeKind.Indicator, descriptor.Kind);
        Assert.Equal("CMF", descriptor.DisplayName);
        Assert.Equal("CMF {period}", descriptor.FaceTemplate);

        PortSpec valuePort = Assert.Single(descriptor.Outputs, p => p.Name == "value");
        Assert.Equal(PortUnit.Ratio, valuePort.Unit);
        Assert.Equal(-1m, valuePort.Min);
        Assert.Equal(1m, valuePort.Max);

        ParamSpec periodParam = Assert.Single(descriptor.Params, p => p.Name == "period");
        Assert.Equal("20", periodParam.Default);

        JsonObject schema = DocumentSchemaExporter.Export();
        JsonObject cmfParams = schema["$defs"]!["nodeParams"]!["ind.cmf"]!["properties"]!.AsObject();
        Assert.Equal(20, cmfParams["period"]!["default"]!.GetValue<int>());
        Assert.Equal("int", cmfParams["period"]!["x-bytex"]!["kind"]!.GetValue<string>());
    }

    [Fact]
    public void Validator_accepts_valid_ind_cmf_and_refuses_non_positive_period()
    {
        ValidationReport valid = new DocumentValidator().Validate(DocumentJson.Deserialize(DocumentJsonWithPeriod(14)));
        Assert.True(valid.IsValid, string.Join("; ", valid.Findings));

        ValidationReport invalid = new DocumentValidator().Validate(DocumentJson.Deserialize(DocumentJsonWithPeriod(0)));
        Assert.False(invalid.IsValid);
    }

    [Fact]
    public void Ind_cmf_matches_standalone_ChaikinMoneyFlow_across_warmup_and_live_bars()
    {
        const int period = 10;
        const int warmupBars = 40;
        const int liveBars = 60;

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries candleSeries = Fixtures.MinuteBars(instrument);
        IReadOnlyList<Bar> all = Fixtures.RandomWalkBars(instrument, candleSeries, warmupBars + liveBars);

        ChaikinMoneyFlow standalone = new(period);
        Dictionary<long, decimal> expectedByTs = new();
        foreach (Bar bar in all)
        {
            standalone.Update(bar);
            if (standalone.IsInitialized)
            {
                expectedByTs[bar.EventTime.Value] = standalone.Value;
            }
        }

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "cmf-node-parity" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT)],
        });
        engine.AddData(all.Skip(warmupBars).Cast<IData>());

        DocumentStrategy strategy = new(new DocumentStrategyConfig
        {
            Document = DocumentJson.Deserialize(DocumentJsonWithPeriod(period)),
            StrategyId = new StrategyId("CmfParity-001"),
            WarmupHistory = [.. all.Take(warmupBars)],
        });
        engine.AddStrategy(strategy);
        engine.Run();

        int matchedWarmup = 0;
        foreach ((long barTs, IReadOnlyDictionary<string, string> values) in strategy.WarmupValues)
        {
            if (values.TryGetValue("cmf:value", out string? text))
            {
                decimal actual = decimal.Parse(text, CultureInfo.InvariantCulture);
                Assert.True(expectedByTs.TryGetValue(barTs, out decimal expected), $"unexpected warmup timestamp {barTs}");
                Assert.Equal(expected, actual);
                matchedWarmup++;
            }
        }

        // DocumentStrategy replays TakeLast(3 * (period + 1)) = 33 warmup bars; the last 24 have CMF(10) initialized.
        int expectedReplayed = Math.Min(warmupBars, (period + 1) * 3);
        Assert.Equal(expectedReplayed, strategy.WarmupValues.Count);
        Assert.Equal(expectedReplayed - period + 1, matchedWarmup);

        decimal finalNodeValue = Assert.IsType<decimal>(strategy.LastValues["cmf:value"]);
        Assert.Equal(standalone.Value, finalNodeValue);
        Assert.True(Assert.IsType<bool>(strategy.LastValues["cmf:ready"]));
    }

    [Fact]
    public void Ind_cmf_runs_identically_under_comma_decimal_culture()
    {
        StrategyDocument invariantDoc = DocumentJson.Deserialize(DocumentJsonWithPeriod(8));
        (_, DocumentStrategy invariantRun) = Fixtures.RunBacktest(invariantDoc, bars: 80);
        decimal expected = Assert.IsType<decimal>(invariantRun.LastValues["cmf:value"]);

        using CommaDecimalCulture culture = new();
        StrategyDocument commaDoc = DocumentJson.Deserialize(DocumentJsonWithPeriod(8));
        (_, DocumentStrategy commaRun) = Fixtures.RunBacktest(commaDoc, bars: 80);
        decimal actual = Assert.IsType<decimal>(commaRun.LastValues["cmf:value"]);

        Assert.Equal(expected, actual);
    }
}
