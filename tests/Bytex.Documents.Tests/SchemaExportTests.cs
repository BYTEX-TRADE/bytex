using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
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
        Assert.Equal(["last", "bid", "ask", "mid"], donchian["priceType"]!["anyOf"]![0]!["enum"]!.AsArray().Select(c => c!.GetValue<string>()));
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
            sizing["properties"]!["mode"]!["anyOf"]![0]!["enum"]!.AsArray().Select(c => c!.GetValue<string>()));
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

    // Why: a document parameter may carry text as well as a number - an enum that one switch flips for every node that
    // reads it, or a string - and the validator and the runtime both follow {"$param": name} to one (ShortOnSpotTests).
    // The schema a builder checks a document against before the engine reads it has to allow the same document, or the
    // two disagree about a document the engine runs.
    [Fact]
    public void A_text_parameter_and_a_reference_to_it_are_allowed_as_the_validator_allows_them()
    {
        StrategyDocument document = Fixtures.Example("ema-cross");
        document = document with
        {
            Parameters =
            [
                .. document.Parameters,
                new ParameterDef { Name = "dir", Type = "enum", Value = "buy", Choices = ["buy", "sell"] },
                new ParameterDef { Name = "label", Type = "string", Value = "trend" },
            ],
            Nodes =
            [
                .. document.Nodes.Select(n => n.Id == "buy"
                    ? n with { Params = JsonDocument.Parse("""{ "side": { "$param": "dir" }, "orderType": "market", "sizing": { "mode": "fixed", "value": { "$param": "size" } }, "onlyWhenFlat": true, "tag": { "$param": "label" } }""").RootElement.Clone() }
                    : n),
            ],
        };
        Validation.ValidationReport report = new Validation.DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));

        JsonObject schema = Schema();
        JsonObject members = schema["properties"]!.AsObject();
        JsonNode written = JsonNode.Parse(DocumentJson.Serialize(document))!;

        Assert.True(Accepts(schema, members["parameters"]!, written["parameters"]), "the schema refuses a parameter of type string, which the validator accepts");
        Assert.True(Accepts(schema, members["nodes"]!, written["nodes"]), "the schema refuses a node parameter given as a reference to a text parameter");

        // And it still refuses what the validator refuses: a choice that is not one.
        JsonNode sideways = written["nodes"]!.DeepClone();
        sideways.AsArray().Single(n => n!["id"]!.GetValue<string>() == "buy")!["params"]!["side"] = "sideways";
        Assert.False(Accepts(schema, members["nodes"]!, sideways));
    }

    /// <summary>
    /// The part of JSON Schema (draft 2020-12) this exporter writes: $ref, const, enum, type, pattern, required,
    /// properties, additionalProperties, items, allOf, anyOf, oneOf and if/then/else.
    /// </summary>
    private static bool Accepts(JsonObject root, JsonNode schema, JsonNode? value)
    {
        JsonObject s = schema.AsObject();
        if (s["$ref"] is JsonNode reference)
        {
            JsonNode target = root;
            foreach (string segment in reference.GetValue<string>().TrimStart('#', '/').Split('/'))
            {
                target = target[segment]!;
            }

            if (!Accepts(root, target, value))
            {
                return false;
            }
        }

        JsonValueKind kind = value?.GetValueKind() ?? JsonValueKind.Null;
        if (s["const"] is JsonNode constant && !JsonNode.DeepEquals(constant, value))
        {
            return false;
        }

        if (s["enum"] is JsonArray choices && !choices.Any(c => JsonNode.DeepEquals(c, value)))
        {
            return false;
        }

        if (s["type"] is JsonValue type && type.GetValue<string>() switch
        {
            "string" => kind != JsonValueKind.String,
            "number" => kind != JsonValueKind.Number,
            "integer" => kind != JsonValueKind.Number,
            "boolean" => kind is not (JsonValueKind.True or JsonValueKind.False),
            "object" => kind != JsonValueKind.Object,
            "array" => kind != JsonValueKind.Array,
            _ => false,
        })
        {
            return false;
        }

        if (s["pattern"] is JsonNode pattern && kind == JsonValueKind.String
            && !System.Text.RegularExpressions.Regex.IsMatch(value!.GetValue<string>(), pattern.GetValue<string>()))
        {
            return false;
        }

        if (value is JsonObject obj)
        {
            if (s["required"] is JsonArray required && !required.All(r => obj.ContainsKey(r!.GetValue<string>())))
            {
                return false;
            }

            JsonObject? properties = s["properties"] as JsonObject;
            foreach ((string name, JsonNode? member) in obj)
            {
                if (properties?[name] is JsonNode property ? !Accepts(root, property, member) : s["additionalProperties"] is JsonNode extra && !extra.GetValue<bool>())
                {
                    return false;
                }
            }
        }

        if (value is JsonArray array && s["items"] is JsonNode items && !array.All(item => Accepts(root, items, item)))
        {
            return false;
        }

        if (s["allOf"] is JsonArray allOf && !allOf.All(branch => Accepts(root, branch!, value)))
        {
            return false;
        }

        if (s["if"] is JsonNode condition
            && (Accepts(root, condition, value) ? s["then"] is JsonNode then && !Accepts(root, then, value) : s["else"] is JsonNode otherwise && !Accepts(root, otherwise, value)))
        {
            return false;
        }

        if (s["oneOf"] is JsonArray oneOf && oneOf.Count(branch => Accepts(root, branch!, value)) != 1)
        {
            return false;
        }

        return s["anyOf"] is not JsonArray anyOf || anyOf.Any(branch => Accepts(root, branch!, value));
    }
}
