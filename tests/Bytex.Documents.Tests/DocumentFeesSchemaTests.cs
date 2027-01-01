using System.Text.Json.Nodes;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

public class DocumentFeesSchemaTests
{
    [Theory]
    [InlineData("""{"mode":"venue"}""")]
    [InlineData("""{"mode":"custom","maker":"0.0002","taker":"0.0005","note":"VIP tier"}""")]
    [InlineData("""{"mode":"fixed","perFill":"1.5"}""")]
    public void A_serialized_fees_block_carries_only_what_the_schema_allows(string fees)
    {
        JsonNode written = JsonNode.Parse($$"""{"name":"fees","fees":{{fees}}}""")!;

        StrategyDocument document = DocumentJson.Deserialize(written.ToJsonString());
        JsonNode serialized = JsonNode.Parse(DocumentJson.Serialize(document))!["fees"]!;

        JsonNode schema = DocumentSchemaExporter.Export()["properties"]!["fees"]!;
        Assert.False(schema["additionalProperties"]!.GetValue<bool>());
        var allowed = schema["properties"]!.AsObject().Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        Assert.All(serialized.AsObject(), property => Assert.Contains(property.Key, allowed));
    }

    [Fact]
    public void A_document_written_with_the_computed_fee_flags_is_still_read()
    {
        StrategyDocument document = DocumentJson.Deserialize(
            """{"name":"fees","fees":{"mode":"venue","isVenue":true,"isCustom":false,"isFixed":false}}""");

        Assert.True(document.Fees!.IsVenue);
    }
}
