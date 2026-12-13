using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bytex.Core.Model.Identifiers;
using Bytex.Documents.Catalog;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

// Why: the exported JSON Schema is what a builder validates a document against before the engine ever sees it, so it
// has to describe the same document the engine reads - every member, every node type of the catalog it was given, and
// a parameter reference wherever a number may be one.
public class SchemaExportTests
{
    private static JsonObject Schema() => DocumentSchemaExporter.Export();

    [Fact]
    public void The_schema_describes_every_member_of_the_document_it_validates()
    {
        JsonObject properties = Schema()["properties"]!.AsObject();

        IEnumerable<string> members = typeof(StrategyDocument)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetMethod is not null && p.Name != "EqualityContract")
            .Select(p => char.ToLowerInvariant(p.Name[0]) + p.Name[1..]);

        foreach (string member in members)
        {
            Assert.True(properties.ContainsKey(member), $"the schema says nothing about {member}, which a document carries");
        }

        // The schema refuses what the document has no room for, so the two cannot drift apart unnoticed.
        Assert.False(Schema()["additionalProperties"]!.GetValue<bool>());
        Assert.Equal(properties.Count, members.Count());
    }

    [Fact]
    public void A_node_type_the_catalog_does_not_know_is_not_allowed()
    {
        JsonObject schema = Schema();
        JsonArray allowed = schema["properties"]!["nodes"]!["items"]!["properties"]!["type"]!["enum"]!.AsArray();

        Assert.Equal(
            NodeCatalog.Default.Types.Select(t => t.Type).OrderBy(t => t, StringComparer.Ordinal),
            allowed.Select(t => t!.GetValue<string>()).OrderBy(t => t, StringComparer.Ordinal));
    }

    [Fact]
    public void Each_type_brings_the_schema_of_its_own_parameters()
    {
        JsonObject defs = Schema()["$defs"]!["nodeParams"]!.AsObject();

        Assert.Equal(NodeCatalog.Default.Types.Count, defs.Count);

        JsonObject donchian = defs["ind.donchian"]!.AsObject()["properties"]!.AsObject();
        Assert.Equal("#/$defs/paramValue", donchian["period"]!["$ref"]!.GetValue<string>());
        Assert.Equal(20, donchian["period"]!["default"]!.GetValue<int>());
        Assert.Equal("int", donchian["period"]!["x-bytex"]!["kind"]!.GetValue<string>());
        Assert.Equal("boolean", donchian["excludeCurrent"]!["type"]!.GetValue<string>());
        Assert.False(donchian["excludeCurrent"]!["default"]!.GetValue<bool>());
        Assert.Equal(["last", "bid", "ask", "mid"], donchian["priceType"]!["enum"]!.AsArray().Select(c => c!.GetValue<string>()));
    }

    [Fact]
    public void A_number_may_be_a_literal_a_numeric_string_or_a_parameter_reference()
    {
        JsonArray oneOf = Schema()["$defs"]!["paramValue"]!["oneOf"]!.AsArray();

        Assert.Equal(3, oneOf.Count);
        Assert.Equal("number", oneOf[0]!["type"]!.GetValue<string>());
        Assert.Equal("string", oneOf[1]!["type"]!.GetValue<string>());
        Assert.Equal(["$param"], oneOf[2]!["required"]!.AsArray().Select(r => r!.GetValue<string>()));
        Assert.False(oneOf[2]!["additionalProperties"]!.GetValue<bool>());
    }

    [Fact]
    public void A_smaller_catalog_makes_a_smaller_schema()
    {
        NodeCatalog only = new([NodeCatalog.Default.Find("ind.ema")!]);

        JsonObject schema = DocumentSchemaExporter.Export(only);

        Assert.Equal(["ind.ema"], schema["properties"]!["nodes"]!["items"]!["properties"]!["type"]!["enum"]!.AsArray().Select(t => t!.GetValue<string>()));
        Assert.Equal(["ind.ema"], schema["$defs"]!["nodeParams"]!.AsObject().Select(kv => kv.Key));
    }

    // Why: an option carries a label and a sentence for a person to read, but what a document stores is still the
    // bare value, and the schema a document is validated against must keep listing exactly those.
    [Fact]
    public void A_choice_in_the_schema_is_the_value_a_document_stores()
    {
        JsonObject schema = DocumentSchemaExporter.Export();
        JsonObject sizing = schema["$defs"]!["nodeParams"]!["act.order"]!["properties"]!["sizing"]!.AsObject();

        Assert.Equal(["fixed", "notional", "percentOfBalance", "riskPercent"],
            sizing["properties"]!["mode"]!["enum"]!.AsArray().Select(c => c!.GetValue<string>()));
    }

    [Fact]
    public void The_exported_text_is_json_and_names_the_schema_it_follows()
    {
        string json = DocumentSchemaExporter.ExportJson();

        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", doc.RootElement.GetProperty("$schema").GetString());
        Assert.Equal("object", doc.RootElement.GetProperty("type").GetString());
        Assert.Contains("schemaVersion", doc.RootElement.GetProperty("required").EnumerateArray().Select(r => r.GetString()));
    }

    [Theory]
    [InlineData("ema-cross")]
    [InlineData("breakout-retest")]
    [InlineData("support-bounce")]
    public void The_schema_patterns_match_every_shipped_example_document(string name)
    {
        JsonObject schema = Schema();
        Assert.EndsWith("/2.0.json", schema["$id"]!.GetValue<string>(), StringComparison.Ordinal);

        string versionPattern = schema["properties"]!["schemaVersion"]!["pattern"]!.GetValue<string>();
        string marketKeyPattern = schema["properties"]!["instruments"]!["items"]!["properties"]!["marketKey"]!["pattern"]!.GetValue<string>();

        StrategyDocument example = Fixtures.Example(name);
        Assert.Matches(new Regex(versionPattern, RegexOptions.None, TimeSpan.FromSeconds(1)), example.SchemaVersion);
        Assert.NotEmpty(example.Instruments);
        foreach (InstrumentRef instrument in example.Instruments)
        {
            Assert.Matches(new Regex(marketKeyPattern, RegexOptions.None, TimeSpan.FromSeconds(1)), instrument.MarketKey);
        }
    }

    [Fact]
    public void The_market_key_pattern_accepts_canonical_v2_keys_and_rejects_invalid_ones()
    {
        string pattern = Schema()["properties"]!["instruments"]!["items"]!["properties"]!["marketKey"]!["pattern"]!.GetValue<string>();
        Regex regex = new(pattern, RegexOptions.None, TimeSpan.FromSeconds(1));

        string[] valid =
        [
            new MarketKey(new Symbol("BTCUSDT"), new Venue("SIM")).Value,
            new MarketKey(new Symbol("BTCUSDT-PERP"), new Venue("BYBIT")).Value,
            new MarketKey(new Symbol("BTC-USDT-SWAP"), new Venue("OKX")).Value,
            new MarketKey(new Symbol("BTC.USDT"), new Venue("BINANCE")).Value,
            new MarketKey(new Symbol("BTC/USD"), new Venue("KRAKEN")).Value,
            new MarketKey(new Symbol("ETH_USD"), new Venue("BINANCE_US")).Value,
        ];

        foreach (string key in valid)
        {
            Assert.True(MarketKey.TryParse(key, out _), $"expected MarketKey.TryParse to accept '{key}'");
            Assert.Matches(regex, key);
        }

        string[] invalid =
        [
            "BTCUSDT.BINANCE",
            "BTCUSDT",
            "bx-market:v1/SIM/BTCUSDT",
            "bx-market:v2/SIM.EX/BTCUSDT",
            "bx-market:v2/SIM/",
            "bx-market:v2//BTCUSDT",
            "bx-market:v2/SIM/BTC/USDT",
            "bx-market:v2/SIM/BTC%2fUSD",
            "bx-market:v2/SIM/BTC USDT",
        ];

        foreach (string key in invalid)
        {
            Assert.False(MarketKey.TryParse(key, out _), $"expected MarketKey.TryParse to reject '{key}'");
            Assert.DoesNotMatch(regex, key);
        }
    }

    [Fact]
    public void The_schema_version_pattern_matches_v2_and_rejects_other_major_versions()
    {
        string pattern = Schema()["properties"]!["schemaVersion"]!["pattern"]!.GetValue<string>();
        Regex regex = new(pattern, RegexOptions.None, TimeSpan.FromSeconds(1));

        Assert.Matches(regex, StrategyDocument.CurrentSchemaVersion);
        Assert.Matches(regex, "2.7");
        Assert.DoesNotMatch(regex, "1.0");
        Assert.DoesNotMatch(regex, "3.0");
        Assert.DoesNotMatch(regex, "2.");
        Assert.DoesNotMatch(regex, "2.x");
    }
}
