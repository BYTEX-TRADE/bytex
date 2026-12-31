using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

public partial class DocumentFrameTests
{
    [Theory]
    [InlineData("strict")]
    [InlineData("comments")]
    [InlineData("trailingComma")]
    public void Issue2756_Provider_and_document_reader_accept_the_same_file(string syntax)
    {
        string json = DocumentJson.Serialize(Pulses(), false);
        string content = syntax switch
        {
            "comments" => json.Insert(1, "/* comment */"),
            "trailingComma" => json.Insert(json.Length - 1, ","),
            _ => json,
        };
        var parsed = DocumentJson.Deserialize(content);
        Assert.Empty(new DocumentValidator().Validate(parsed).Blocks);
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, content);
            StrategyDefinition definition = new(DocumentStrategyProvider.ProviderId, "file",
                JsonSerializer.SerializeToElement(new { documentPath = path }));
            var loaded = DocumentStrategyProvider.ParsePayload(definition).Document;
            Assert.Equal(DocumentJson.Serialize(parsed), DocumentJson.Serialize(loaded));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Issue3128_Historical_identity_follows_the_effective_strategy_settings(bool overrideHyphens)
    {
        var document = JsonSerializer.SerializeToElement(Pulses(), DocumentJson.Options);
        StrategyDefinition bare = new(DocumentStrategyProvider.ProviderId, "example", document)
        {
            Config = new StrategyConfig { UseHyphensInClientOrderIds = !overrideHyphens },
        };
        var wrapped = bare with
        {
            Config = null,
            Payload = overrideHyphens
                ? JsonSerializer.SerializeToElement(new { document, useHyphensInClientOrderIds = false })
                : JsonSerializer.SerializeToElement(new { document }),
        };
        string Digest(StrategyDefinition strategy)
        {
            var run = new BacktestRunConfig { Strategies = [strategy], Data = [], Venues = [] };
            var method = typeof(BacktestNode).Assembly.GetType("Bytex.Backtest.HistoricalConfiguration")!
                .GetMethod("Hash", BindingFlags.Static | BindingFlags.NonPublic)!;
            return (string)method.Invoke(null, [run, new Dictionary<MarketKey, Instrument>()])!;
        }
        var a = DocumentStrategyProvider.ParsePayload(bare);
        var b = DocumentStrategyProvider.ParsePayload(wrapped);
        Assert.Equal(a.UseHyphensInClientOrderIds, b.UseHyphensInClientOrderIds);
        using NodeHarness h = new();
        int Fills(StrategyDefinition strategy)
        {
            using var engine = Engine();
            engine.AddData([h.Candle(1, 100m), h.Candle(2, 102m)]);
            engine.AddStrategy(new DocumentStrategyProvider().Create(strategy));
            engine.Run();
            return engine.GetResult().Fills.Count;
        }
        Assert.Equal(2, Fills(bare));
        Assert.Equal(Fills(bare), Fills(wrapped));
        Assert.Equal(Digest(bare), Digest(wrapped));
        var changed = bare with { Config = new StrategyConfig { UseHyphensInClientOrderIds = overrideHyphens } };
        Assert.NotEqual(Digest(bare), Digest(changed));
    }

    [Fact]
    public void Issue3167_Migration_keeps_plugin_settings_opaque()
    {
        const string input = """
            {"schemaVersion":"1.0","name":"custom","instruments":[{"ref":"market","instrumentId":"BTCUSDT.SIM"}],
             "barTypes":[{"ref":"main","instrument":"market","step":5}],
             "nodes":[{"id":"plugin","type":"plugin.custom","params":{"instrumentId":"custom","nested":{"barType":"local"}}}]}
            """;
        var converted = DocumentJson.Deserialize(LegacyDocumentMigration.Convert(input));
        Assert.Equal("bx-market:v2/SIM/BTCUSDT", Assert.Single(converted.Instruments).MarketKey);
        Assert.Equal("main", Assert.Single(converted.CandleSeriesDefinitions).Ref);
        var before = JsonNode.Parse(input)!["nodes"]![0]!["params"];
        var after = JsonNode.Parse(Assert.Single(converted.Nodes).Params!.Value.GetRawText());
        Assert.True(JsonNode.DeepEquals(before, after));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Issue3237_Exported_node_and_nested_object_schemas_match_runtime_unknown_setting_checks(bool nested)
    {
        var schema = DocumentSchemaExporter.Export();
        var action = schema["$defs"]!["nodeParams"]!["act.order"]!;
        var scope = nested ? action["properties"]!["sizing"]! : action;
        bool Permitted(string name) => scope["properties"]!.AsObject().ContainsKey(name) ||
            scope["additionalProperties"]?.GetValue<bool>() != false;
        var settings = nested ? (object)new { sizing = new { vaule = 1 } } : new { sdie = "buy" };
        var d = Pulses();
        var changed = d with { Nodes = d.Nodes.Select(n => n.Id == "buy" ? Node("buy", "act.order", settings) : n).ToList() };
        Assert.Contains(new DocumentValidator().Validate(changed).Blocks, x => x.NodeId == "buy" && x.Code == Codes.ParamUnknown);
        Assert.False(Permitted(nested ? "vaule" : "sdie"));
        Assert.True(Permitted(nested ? "value" : "side"));
        Assert.Null(schema["properties"]!["layout"]!["additionalProperties"]);
    }
}
