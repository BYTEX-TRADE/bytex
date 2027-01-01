using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Plugins;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

// A document keeps a parameter's value and bounds as text ("10"), so a batch that sweeps one of them has to leave
// text there. Written as a JSON number, the field can no longer be read and every run of the batch fails to load.
public sealed class BatchSweepTextFieldTests
{
    private const string Payload = """
        {
          "strategyId": "Swept-1",
          "document": {
            "schemaVersion": "2.0",
            "id": "swept",
            "name": "Swept",
            "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
            "parameters": [
              { "name": "fast", "type": "int", "value": "10", "min": "2", "max": "200" },
              { "name": "longOnly", "type": "bool", "value": "false" }
            ],
            "nodes": [],
            "edges": []
          },
          "parameterOverrides": { "fast": 8 }
        }
        """;

    [Theory]
    [InlineData("document.parameters.0.value", "12")]
    [InlineData("document.parameters.0.max", "50")]
    [InlineData("document.parameters.1.value", "true")]
    [InlineData("strategyId", "42")]
    public void A_swept_text_field_stays_text_and_the_payload_still_loads(string path, string value)
    {
        JsonElement swept = BacktestBatchPlanner.SetValue(JsonSerializer.Deserialize<JsonElement>(Payload), path, value);

        DocumentStrategyConfig config = DocumentStrategyProvider.ParsePayload(
            new StrategyDefinition(DocumentStrategyProvider.ProviderId, "swept", swept));

        Assert.NotNull(config.Document);
        Assert.Equal(value, BacktestBatchPlanner.GetText(swept, path));
    }

    [Fact]
    public void A_swept_number_is_still_written_as_a_number()
    {
        JsonElement swept = BacktestBatchPlanner.SetValue(JsonSerializer.Deserialize<JsonElement>(Payload), "parameterOverrides.fast", "12");

        Assert.Equal(JsonValueKind.Number, swept.GetProperty("parameterOverrides").GetProperty("fast").ValueKind);
    }
}
