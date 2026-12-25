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

public sealed class CompleteRunStopTests
{
    private const string CompleteBeforeOrderDocument = """
        {
          "schemaVersion": "2.0",
          "id": "complete-before-order",
          "name": "Complete run before downstream order",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "always", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
            { "id": "finish", "type": "flow.completeRun" },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.05" }, "onlyWhenFlat": true } }
          ],
          "edges": [
            { "from": "bars:close", "to": "always:a" },
            { "from": "always:out", "to": "finish:trigger" },
            { "from": "always:out", "to": "buy:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    [Fact]
    public void CompleteRun_prevents_subsequent_actions_in_the_same_frame_from_submitting_orders()
    {
        StrategyDocument doc = DocumentJson.Deserialize(CompleteBeforeOrderDocument);
        ValidationReport report = new DocumentValidator().Validate(doc);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.ToString())));

        (BacktestResult result, DocumentStrategy strategy) = Fixtures.RunBacktest(doc, bars: 10);

        Assert.Equal("finished", strategy.StopReason);
        Assert.Equal(true, strategy.LastValues["finish:done"]);
        Assert.Empty(result.Orders);
        Assert.Empty(result.Positions);
        Assert.Equal(1, strategy.BarFrames);
    }

    [Fact]
    public void CompleteRun_prevents_same_timestamp_tick_frames_before_deferred_stop_from_trading()
    {
        const string TickDocument = """
            {
              "schemaVersion": "2.0",
              "id": "complete-tick-stop",
              "name": "Complete run blocks same-timestamp tick",
              "evaluation": "trade",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "now", "type": "data.price" },
                { "id": "always", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                { "id": "finish", "type": "flow.completeRun" },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.05" }, "onlyWhenFlat": true } }
              ],
              "edges": [
                { "from": "bars:close", "to": "always:a" },
                { "from": "always:out", "to": "finish:trigger" },
                { "from": "now:isTick", "to": "buy:trigger" }
              ],
              "repeat": { "enabled": true }
            }
            """;

        StrategyDocument doc = DocumentJson.Deserialize(TickDocument);
        Assert.True(new DocumentValidator().Validate(doc).IsValid);

        (BacktestResult result, DocumentStrategy strategy) = Fixtures.RunWithTicks(doc, bars: 10);

        Assert.Equal("finished", strategy.StopReason);
        Assert.Equal(0, strategy.TickFrames);
        Assert.Empty(result.Orders);
    }
}
