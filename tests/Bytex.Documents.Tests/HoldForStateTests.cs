using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class HoldForStateTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "hold-for-state-test",
          "name": "HoldFor state across restart",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "pos", "type": "cond.compare", "params": { "op": "gt", "value": 0 } },
            { "id": "hold", "type": "cond.holdFor", "params": { "bars": 4 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.01 } } }
          ],
          "edges": [
            { "from": "bars:close", "to": "pos:a" },
            { "from": "pos:out", "to": "hold:in" },
            { "from": "hold:out", "to": "buy:trigger" }
          ]
        }
        """;

    [Fact]
    public void HoldForNode_preserves_consecutive_count_across_restart()
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        DocumentStrategy before = Fixtures.RunWithSavedState(document, new Dictionary<string, byte[]>(), bars: 2);
        Assert.Equal(2m, before.LastValues["hold:count"]);
        Assert.Equal(false, before.LastValues["hold:out"]);

        DocumentStrategy restarted = Fixtures.RunWithSavedState(document, before.Save(), bars: 2);
        Assert.Equal(4m, restarted.LastValues["hold:count"]);
        Assert.Equal(true, restarted.LastValues["hold:out"]);
    }
}
