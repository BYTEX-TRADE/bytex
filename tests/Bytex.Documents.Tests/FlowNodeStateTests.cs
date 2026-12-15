using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class FlowNodeStateTests
{
    private const string DelayDocument = """
        {
          "schemaVersion": "2.0",
          "id": "delay-state-test",
          "name": "Delay state across restart",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "timer", "type": "flow.timer", "params": { "everyBars": 100, "fireImmediately": true } },
            { "id": "delay", "type": "flow.delay", "params": { "bars": 4 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.01 } } }
          ],
          "edges": [
            { "from": "timer:tick", "to": "delay:in" },
            { "from": "delay:out", "to": "buy:trigger" }
          ]
        }
        """;

    [Fact]
    public void DelayNode_preserves_pending_pulses_across_restart()
    {
        StrategyDocument document = DocumentJson.Deserialize(DelayDocument);
        // Bar 0 fires timer (fireImmediately=true), so delay schedules a pulse due at index 0 + 4 = 4.
        DocumentStrategy before = Fixtures.RunWithSavedState(document, new Dictionary<string, byte[]>(), bars: 2);
        Assert.Equal(false, before.LastValues["delay:out"]);

        // Restart and advance 3 bars (indices 2, 3, 4). At index 4, delay:out must fire.
        DocumentStrategy restarted = Fixtures.RunWithSavedState(document, before.Save(), bars: 3);
        Assert.Equal(true, restarted.LastValues["delay:out"]);
    }
}
