using System.Globalization;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Bytex.Indicators;

namespace Bytex.Documents.Tests;

public sealed class ChaikinMoneyFlowNodeTests
{
    [Fact]
    public void Catalog_exposes_ind_cmf_with_ratio_bounds_and_default_period()
    {
        NodeTypeDescriptor? descriptor = NodeCatalog.Default.Find("ind.cmf");
        Assert.NotNull(descriptor);
        Assert.Equal(NodeKind.Indicator, descriptor!.Kind);
        Assert.Equal("CMF", descriptor.DisplayName);
        Assert.Equal("CMF {period}", descriptor.FaceTemplate);

        PortSpec? valuePort = descriptor.Output("value");
        Assert.NotNull(valuePort);
        Assert.Equal(ValueKind.Series, valuePort!.Kind);
        Assert.Equal(PortUnit.Ratio, valuePort.Unit);
        Assert.Equal(-1m, valuePort.Min);
        Assert.Equal(1m, valuePort.Max);

        ParamSpec? period = descriptor.Param("period");
        Assert.NotNull(period);
        Assert.Equal("20", period!.Default);
        Assert.Equal("1", period.Min);
    }

    [Fact]
    public void Document_using_ind_cmf_validates_runs_deterministically_and_matches_indicator()
    {
        string json = """
        {
          "schemaVersion": "2.0",
          "id": "cmf-pressure-test",
          "name": "CMF pressure test",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [
            { "name": "cmfPeriod", "type": "int", "value": "10", "min": "2", "max": "100", "step": "1" },
            { "name": "entryFloor", "type": "decimal", "value": "0.1", "min": "-1", "max": "1", "step": "0.05" }
          ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "cmf", "type": "ind.cmf", "params": { "period": { "$param": "cmfPeriod" } } },
            { "id": "bullish", "type": "cond.compare", "params": { "op": "gt", "value": { "$param": "entryFloor" } } },
            { "id": "bearish", "type": "cond.compare", "params": { "op": "lt", "value": "-0.1" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.1" }, "onlyWhenFlat": true } },
            { "id": "exit", "type": "act.close" }
          ],
          "edges": [
            { "from": "bars:bars", "to": "cmf:bars" },
            { "from": "cmf:value", "to": "bullish:a" },
            { "from": "cmf:value", "to": "bearish:a" },
            { "from": "bullish:out", "to": "buy:trigger" },
            { "from": "bearish:out", "to": "exit:trigger" }
          ]
        }
        """;

        StrategyDocument document = DocumentJson.Deserialize(json);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.ToString())));

        (BacktestResult first, DocumentStrategy strategyFirst) = Fixtures.RunBacktest(document, bars: 120);
        (BacktestResult second, _) = Fixtures.RunBacktest(document, bars: 120);

        Assert.Equal(Fixtures.Fingerprint(first), Fixtures.Fingerprint(second));
        Assert.True(strategyFirst.LastValues.TryGetValue("cmf:ready", out object? readyObj));
        Assert.Equal(true, readyObj);
        Assert.True(strategyFirst.LastValues.TryGetValue("cmf:value", out object? valueObj));
        decimal nodeCmf = Assert.IsType<decimal>(valueObj);
        Assert.InRange(nodeCmf, -1m, 1m);

        // Independently feed the identical fixture bars into ChaikinMoneyFlow(10) and verify exact equality.
        Bytex.Core.Model.Instruments.Instrument instrument = Fixtures.BtcUsdt();
        Bytex.Core.Model.Data.CandleSeries series = Fixtures.MinuteBars(instrument);
        IReadOnlyList<Bytex.Core.Model.Data.Bar> bars = Fixtures.RandomWalkBars(instrument, series, 120);
        ChaikinMoneyFlow direct = new(10);
        foreach (Bytex.Core.Model.Data.Bar bar in bars)
        {
            direct.Update(bar);
        }

        Assert.Equal(direct.Value, nodeCmf);
    }

    [Fact]
    public void Ind_cmf_document_deserializes_validates_and_evaluates_identically_under_comma_decimal_culture()
    {
        string json = """
        {
          "schemaVersion": "2.0",
          "id": "cmf-culture-test",
          "name": "CMF culture test",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "cmf", "type": "ind.cmf", "params": { "period": 5 } },
            { "id": "gate", "type": "cond.compare", "params": { "op": "gt", "value": "0.05" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.05" }, "onlyWhenFlat": true } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "cmf:bars" },
            { "from": "cmf:value", "to": "gate:a" },
            { "from": "gate:out", "to": "buy:trigger" }
          ]
        }
        """;

        StrategyDocument invariantDoc = DocumentJson.Deserialize(json);
        (BacktestResult invariantResult, DocumentStrategy invariantStrategy) = Fixtures.RunBacktest(invariantDoc, bars: 60);
        Assert.NotNull(invariantStrategy.LastFrame);
        string invariantCmfText = invariantStrategy.LastFrame!.Values["cmf:value"];

        using (new CommaDecimalCulture())
        {
            StrategyDocument hostileDoc = DocumentJson.Deserialize(json);
            ValidationReport report = new DocumentValidator().Validate(hostileDoc);
            Assert.True(report.IsValid);

            (BacktestResult hostileResult, DocumentStrategy hostileStrategy) = Fixtures.RunBacktest(hostileDoc, bars: 60);
            Assert.Equal(Fixtures.Fingerprint(invariantResult), Fixtures.Fingerprint(hostileResult));
            Assert.NotNull(hostileStrategy.LastFrame);
            string hostileCmfText = hostileStrategy.LastFrame!.Values["cmf:value"];
            Assert.Equal(invariantCmfText, hostileCmfText);
            Assert.DoesNotContain(",", hostileCmfText, StringComparison.Ordinal);
            Assert.DoesNotContain("~", hostileCmfText, StringComparison.Ordinal);
        }

        // Catalog export also remains invariant under comma decimal culture.
        string invariantCatalog = NodeCatalog.Default.ExportJson(indented: false);
        using (new CommaDecimalCulture())
        {
            Assert.Equal(invariantCatalog, NodeCatalog.Default.ExportJson(indented: false));
        }

        using JsonDocument parsed = JsonDocument.Parse(invariantCatalog);
        JsonElement cmfNode = parsed.RootElement.GetProperty("types").EnumerateArray()
            .Single(t => t.GetProperty("type").GetString() == "ind.cmf");
        JsonElement valueOutput = cmfNode.GetProperty("outputs").EnumerateArray()
            .Single(o => o.GetProperty("name").GetString() == "value");
        Assert.Equal("ratio", valueOutput.GetProperty("unit").GetString());
        Assert.Equal("-1", valueOutput.GetProperty("min").GetString());
        Assert.Equal("1", valueOutput.GetProperty("max").GetString());
        Assert.Equal("20", cmfNode.GetProperty("params").EnumerateArray()
            .Single(p => p.GetProperty("name").GetString() == "period")
            .GetProperty("default").GetString());
    }
}
