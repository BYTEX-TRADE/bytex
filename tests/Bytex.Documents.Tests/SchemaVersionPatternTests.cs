using System.Text.Json.Nodes;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

// Why: the exported JSON Schema is what a builder, an editor or an assistant checks a document against before the
// engine ever reads it, and its schemaVersion property was still pinned to the first version of the format.
//
// StrategyDocument.CurrentSchemaVersion is "2.0" and DocumentValidator refuses anything that is not 2.x - but the
// exporter emitted {"type": "string", "pattern": "^1\\.[0-9]+$"} for schemaVersion. A tool that validates a document
// against the exported schema therefore rejects every document the engine accepts, which is the one direction of
// disagreement a schema must never have: it is there to refuse what the engine would refuse, not what it would run.
//
// DocumentSchemaExporter's own $id still names strategy-document/1.0.json, which is the identifier of the schema
// document and not of the documents it describes, so it is left alone here.
public sealed class SchemaVersionPatternTests
{
    [Fact]
    public void The_schema_accepts_the_schema_version_the_engine_accepts()
    {
        Assert.Equal("2.0", StrategyDocument.CurrentSchemaVersion);

        JsonObject schema = DocumentSchemaExporter.Export();
        string pattern = schema["properties"]!["schemaVersion"]!["pattern"]!.GetValue<string>();

        Assert.Matches(pattern, StrategyDocument.CurrentSchemaVersion);
    }

    [Fact]
    public void The_schema_and_the_validator_agree_on_which_versions_are_read()
    {
        JsonObject schema = DocumentSchemaExporter.Export();
        string pattern = schema["properties"]!["schemaVersion"]!["pattern"]!.GetValue<string>();

        // The validator reads the current version and any 2.x within it; 1.0 is converted by LegacyDocumentMigration
        // before the engine sees it, so a 1.0 document is not one the engine reads.
        Assert.Matches(pattern, "2.0");
        Assert.Matches(pattern, "2.7");
        Assert.DoesNotMatch(pattern, "1.0");
    }
}
