using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class AfterBarsStateTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "after-bars-state-test",
          "name": "AfterBars state across restart",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "pos", "type": "cond.compare", "params": { "op": "gt", "value": 0 } },
            { "id": "once", "type": "cond.once", "params": { "resetOnPhaseEntry": false } },
            { "id": "note", "type": "act.note", "params": { "message": "armed" } },
            { "id": "after", "type": "cond.time.afterBars", "params": { "bars": 4 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.01 } } }
          ],
          "edges": [
            { "from": "bars:close", "to": "pos:a" },
            { "from": "pos:out", "to": "once:in" },
            { "from": "once:out", "to": "note:trigger" },
            { "from": "note:done", "to": "after:since" },
            { "from": "after:out", "to": "buy:trigger" }
          ]
        }
        """;

    [Fact]
    public void AfterBarsNode_preserves_since_index_across_restart()
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        DocumentStrategy before = Fixtures.RunWithSavedState(document, new Dictionary<string, byte[]>(), bars: 2);
        Assert.Equal(1m, before.LastValues["after:elapsed"]);
        Assert.Equal(false, before.LastValues["after:out"]);

        DocumentStrategy restarted = Fixtures.RunWithSavedState(document, before.Save(), bars: 3);
        Assert.Equal(4m, restarted.LastValues["after:elapsed"]);
        Assert.Equal(true, restarted.LastValues["after:out"]);
    }
}
