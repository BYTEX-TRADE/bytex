using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;
using Bytex.Core.Migration;

namespace Bytex.Documents.Schema;

/// <summary>Converts a BYTEX v1 document without touching its original file.</summary>
public static class LegacyDocumentMigration
{
    public static string Convert(string json)
    {
        JsonNode? parsed = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });
        if (parsed is null)
        {
            throw new JsonException("The document is empty.");
        }

        if (parsed is not JsonObject root)
        {
            throw new JsonException("The document root must be a JSON object.");
        }

        if (root["schemaVersion"] is not JsonValue versionNode
            || !versionNode.TryGetValue<string>(out string? schemaVersion)
            || schemaVersion != "1.0")
        {
            throw new JsonException("Only BYTEX document version 1.0 is accepted by this migration.");
        }

        Rename(root);
        root["schemaVersion"] = StrategyDocument.CurrentSchemaVersion;
        if (!root.ContainsKey("id"))
        {
            // The document model's random default would make identical-input retries produce different output.
            root["id"] = System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("bytex-v2-document-migration\0" + json)))[..32].ToLowerInvariant();
        }

        if (root["instruments"] is JsonNode instrumentsNode)
        {
            if (instrumentsNode is not JsonArray instruments)
            {
                throw new JsonException("The legacy 'instruments' field must be a JSON array.");
            }

            foreach (JsonNode? market in instruments)
            {
                if (market is JsonObject instrument && instrument["marketKey"] is JsonNode identityNode)
                {
                    if (identityNode is not JsonValue identity || !identity.TryGetValue<string>(out string? rawIdentity))
                    {
                        throw new JsonException("The legacy instrument 'marketKey' must be a string.");
                    }

                    instrument["marketKey"] = LegacyIdentityReader.ReadMarket(rawIdentity).Value;
                }
            }
        }

        if (root["candleSeriesDefinitions"] is JsonNode definitionsNode)
        {
            if (definitionsNode is not JsonArray definitions)
            {
                throw new JsonException("The legacy 'candleSeriesDefinitions' field must be a JSON array.");
            }

            foreach (JsonNode? item in definitions)
            {
                if (item is JsonObject series)
                {
                    string? rawSource = null;
                    if (series["source"] is JsonNode sourceNode)
                    {
                        if (sourceNode is not JsonValue sourceValue || !sourceValue.TryGetValue<string>(out rawSource))
                        {
                            throw new JsonException("The legacy candle origin must be a string.");
                        }
                    }

                    series["source"] = rawSource?.ToLowerInvariant() switch
                    {
                        null or "external" => "provider",
                        "internal" => "computed",
                        _ => throw new JsonException("The legacy candle origin is unknown."),
                    };
                }
            }
        }

        // Strict deserialization refuses unknown settings rather than losing them during conversion.
        return DocumentJson.Serialize(DocumentJson.Deserialize(root.ToJsonString()));
    }

    private static void Rename(JsonNode? node)
    {
        if (node is JsonArray array)
        {
            foreach (JsonNode? child in array)
            {
                Rename(child);
            }
        }
        else if (node is JsonObject obj)
        {
            foreach (string key in obj.Select(pair => pair.Key).ToArray())
            {
                JsonNode? child = obj[key];
                Rename(child);
                string renamed = key switch
                {
                    "instrumentId" => "marketKey",
                    "barTypes" => "candleSeriesDefinitions",
                    "barType" => "candleSeries",
                    _ => key,
                };
                if (renamed != key)
                {
                    if (obj.ContainsKey(renamed))
                    {
                        throw new JsonException($"Both '{key}' and '{renamed}' are present.");
                    }
                    obj.Remove(key);
                    obj[renamed] = child;
                }
            }
        }
    }
}
