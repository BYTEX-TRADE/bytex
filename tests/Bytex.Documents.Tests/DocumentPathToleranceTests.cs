using System.Text.Json;
using Bytex.Core.Plugins;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

// Why: a document is read by two different code paths, and they disagreed about what a legal document is.
//
// DocumentJson.Create sets AllowTrailingCommas and skips comments, and docs/concepts/documents.md says so in words:
// "camelCase names, enums as camelCase strings, prices, sizes, and money as strings parsed to decimal, nulls left
// out, comments and trailing commas tolerated on the way in". The validator reads a document through those options,
// so `bytex documents validate` reports a document with a trailing comma or a comment as valid.
//
// The payload shape that names a file did not: WithDocumentFrom called JsonDocument.Parse(text) with no options,
// whose defaults are the opposite of both. The same file that `documents validate` accepted as valid threw while the
// run was being built, as an unhandled InvalidOperationException from PluginRegistry.CreateStrategy carrying an
// English parser message and a line number in no file the operator ever opened:
//
//   Unhandled exception: System.InvalidOperationException: Strategy definition '…' is invalid: The JSON array
//   contains a trailing comma at the end which is not supported in this mode. Change the reader options.
//   LineNumber: 19 | BytePositionInLine: 2.
//
// A validator that accepts what the runtime then refuses is worse than no validator: it is a promise the engine does
// not keep. These tests hold the two paths to the same rule.
public sealed class DocumentPathToleranceTests
{
    private const string DocumentWithComma = """
        {
          "schemaVersion": "2.0",
          "id": "document-path-tolerance",
          "name": "Document path tolerance",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "ema", "type": "ind.ema", "params": { "period": 5 } },
            { "id": "positive", "type": "cond.compare", "params": { "op": "gt", "value": 0 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.05 }, "onlyWhenFlat": true } },
          ],
          "edges": [
            { "from": "bars:bars", "to": "ema:bars" },
            { "from": "ema:value", "to": "positive:a" },
            { "from": "positive:out", "to": "buy:trigger" },
          ],
          "repeat": { "enabled": true },
        }
        """;

    private const string DocumentWithComment = """
        {
          "schemaVersion": "2.0",
          "id": "document-path-tolerance",
          "name": "Document path tolerance",
          // the reader keeps the comment out of the document it hands on
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "ema", "type": "ind.ema", "params": { "period": 5 } },
            { "id": "positive", "type": "cond.compare", "params": { "op": "gt", "value": 0 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.05 }, "onlyWhenFlat": true } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "ema:bars" },
            { "from": "ema:value", "to": "positive:a" },
            { "from": "positive:out", "to": "buy:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    public static TheoryData<string, string> ToleratedDocuments() => new()
    {
        { "a trailing comma", DocumentWithComma },
        { "a comment", DocumentWithComment },
    };

    /// <summary>The same document written strictly, for the comparison after the tolerance.</summary>
    private const string DocumentWithNothingTolerated = """
        {
          "schemaVersion": "2.0",
          "id": "document-path-tolerance",
          "name": "Document path tolerance",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "ema", "type": "ind.ema", "params": { "period": 5 } },
            { "id": "positive", "type": "cond.compare", "params": { "op": "gt", "value": 0 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.05 }, "onlyWhenFlat": true } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "ema:bars" },
            { "from": "ema:value", "to": "positive:a" },
            { "from": "positive:out", "to": "buy:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    /// <summary>
    /// The reported defect: what the validator accepts by the documented rule, the payload that names a file has to
    /// accept too. A document that validates must load.
    /// </summary>
    [Theory]
    [MemberData(nameof(ToleratedDocuments))]
    public void A_document_that_validates_loads_from_a_path_as_well(string what, string document)
    {
        // The validator's own reading of the text: this is the rule the document has to meet.
        StrategyDocument throughValidator = DocumentJson.Deserialize(document);
        Assert.Equal("document-path-tolerance", throughValidator.Id);

        using PathPayload payload = PathPayload.For(document);

        DocumentStrategyConfig config = DocumentStrategyProvider.ParsePayload(payload.Definition);

        Assert.Equal("document-path-tolerance", config.Document.Id);
        Assert.Equal(4, config.Document.Nodes.Count);
    }

    /// <summary>
    /// Tolerating the comma or the comment must not change what the document says: the document read from the loose
    /// text and the one read from the same text written strictly have to come out identical. The tolerance is a
    /// reading rule, not a second interpretation of the format.
    /// </summary>
    [Theory]
    [MemberData(nameof(ToleratedDocuments))]
    public void Tolerating_a_comma_or_a_comment_does_not_change_the_document(string what, string document)
    {
        using PathPayload loose = PathPayload.For(document);
        using PathPayload strict = PathPayload.For(DocumentWithNothingTolerated);

        DocumentStrategyConfig fromLoose = DocumentStrategyProvider.ParsePayload(loose.Definition);
        DocumentStrategyConfig fromStrict = DocumentStrategyProvider.ParsePayload(strict.Definition);

        Assert.Equal(DocumentJson.Serialize(fromStrict.Document, indented: false), DocumentJson.Serialize(fromLoose.Document, indented: false));
    }

    private sealed class PathPayload : IDisposable
    {
        private readonly string _directory;

        private PathPayload(StrategyDefinition definition, string directory)
        {
            Definition = definition;
            _directory = directory;
        }

        public StrategyDefinition Definition { get; }

        public static PathPayload For(string document)
        {
            string directory = Path.Combine(Path.GetTempPath(), "bytex-tolerance-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(directory);
            string file = Path.Combine(directory, "document.json");
            File.WriteAllText(file, document);
            string payload = $"{{ \"documentPath\": {JsonSerializer.Serialize(file)} }}";
            return new PathPayload(new StrategyDefinition(DocumentStrategyProvider.ProviderId, "doc", JsonDocument.Parse(payload).RootElement.Clone()), directory);
        }

        public void Dispose()
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
    }
}
