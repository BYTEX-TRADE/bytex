using System.Text.Json.Nodes;
using Bytex.Documents.Schema;
using CascadeGuard;

namespace StressReplay;

/// <summary>Turns one document into the guarded and unguarded pair a comparison needs.</summary>
public static class GuardWiring
{
    /// <summary>A trip count three warnings cannot reach.</summary>
    public const int Off = 4;

    private const string Guard = "cascadeGuard";

    public static bool HasGuard(string json) => Nodes(Parse(json)).Any(n => TypeOf(n) == CascadeGuardPlugin.GuardType);

    /// <summary>The same document with every guard in it switched off.</summary>
    public static string SwitchOff(string json)
    {
        JsonObject document = Parse(json);
        foreach (JsonObject node in Nodes(document).Where(n => TypeOf(n) == CascadeGuardPlugin.GuardType))
        {
            JsonObject settings = node["params"] as JsonObject ?? [];
            settings["minSignals"] = Off;
            node["params"] = settings;
        }

        return document.ToJsonString();
    }

    /// <summary>
    /// Adds a guard to a long-only document that has none: every buy is gated on <c>safe</c>, and <c>tripped</c> closes
    /// the position. Documents the wiring cannot cover are refused rather than half covered.
    /// </summary>
    public static string Add(string json, bool exposeSettings = false)
    {
        JsonObject document = Parse(json);
        JsonArray nodes = document["nodes"]!.AsArray();
        JsonArray edges = document["edges"]!.AsArray();
        List<string> entries = [];
        foreach (JsonObject node in Nodes(document))
        {
            string type = TypeOf(node);
            if (type is "act.grid" or "act.dca")
            {
                throw new NotSupportedException($"'{type}' rests orders over many bars; wire the guard into this document by hand.");
            }

            if (type is not ("act.order" or "act.bracket" or "act.ladder") || Setting(node, "reduceOnly") == "true")
            {
                continue;
            }

            if (Setting(node, "side") == "sell")
            {
                throw new NotSupportedException("This document opens shorts; wire a guard with protect = short into it by hand.");
            }

            entries.Add(node["id"]!.GetValue<string>());
        }

        AddObserver(document, exposeSettings);
        foreach (string entry in entries)
        {
            string gate = Guard + "Gate_" + entry;
            foreach (JsonObject edge in edges.OfType<JsonObject>().Where(e => e["to"]!.GetValue<string>() == entry + ":trigger"))
            {
                edge["to"] = gate + ":in";
            }

            nodes.Add(new JsonObject { ["id"] = gate, ["type"] = "flow.gate" });
            edges.Add(Edge(Guard + ":safe", gate + ":enable"));
            edges.Add(Edge(gate + ":out", entry + ":trigger"));
        }

        nodes.Add(new JsonObject { ["id"] = Guard + "Close", ["type"] = "act.close" });
        edges.Add(Edge(Guard + ":tripped", Guard + "Close:trigger"));
        return document.ToJsonString();
    }

    /// <summary>Adds a guard nothing listens to, which costs its runtime and changes no trade.</summary>
    public static string Observe(string json)
    {
        JsonObject document = Parse(json);
        AddObserver(document);
        return document.ToJsonString();
    }

    /// <summary>Points a single-instrument document at another market and bar length.</summary>
    public static string Retarget(string json, string marketKey, int minutes)
    {
        JsonObject document = Parse(json);
        JsonArray instruments = document["instruments"]!.AsArray();
        JsonArray series = document["candleSeriesDefinitions"]!.AsArray();
        if (instruments.Count != 1 || series.Count != 1)
        {
            throw new NotSupportedException("Only a document with one instrument and one candle series can be retargeted.");
        }

        instruments[0]!["marketKey"] = marketKey;
        series[0]!["step"] = minutes;
        series[0]!["aggregation"] = "minute";
        return document.ToJsonString();
    }

    public static StrategyDocument Read(string json) => DocumentJson.Deserialize(json);

    private static void AddObserver(JsonObject document, bool exposeSettings = false)
    {
        JsonArray nodes = document["nodes"]!.AsArray();
        JsonArray edges = document["edges"]!.AsArray();
        string bars = Nodes(document).FirstOrDefault(n => TypeOf(n) == "data.bars")?["id"]!.GetValue<string>()
            ?? throw new NotSupportedException("The document has no data.bars node to feed the guard.");
        nodes.Add(new JsonObject { ["id"] = Guard + "Funding", ["type"] = "data.funding" });
        JsonObject guard = new() { ["id"] = Guard, ["type"] = CascadeGuardPlugin.GuardType };
        if (exposeSettings)
        {
            JsonArray parameters = document["parameters"] as JsonArray ?? [];
            JsonObject settings = [];
            foreach ((string name, string type, string value) in new[] { ("minSignals", "int", "2"), ("volJump", "decimal", "3"), ("fundingPercentile", "decimal", "90") })
            {
                parameters.Add(new JsonObject { ["name"] = name, ["type"] = type, ["label"] = name, ["value"] = value });
                settings[name] = new JsonObject { ["$param"] = name };
            }

            document["parameters"] = parameters;
            guard["params"] = settings;
        }

        nodes.Add(guard);
        edges.Add(Edge(bars + ":bars", Guard + ":bars"));
        edges.Add(Edge(Guard + "Funding:rate", Guard + ":funding"));

        JsonArray requires = document["requires"] as JsonArray ?? [];
        requires.Add(new JsonObject { ["prefix"] = CascadeGuardPlugin.Prefix, ["package"] = "CascadeGuard", ["minVersion"] = "1.0" });
        document["requires"] = requires;
    }

    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    private static List<JsonObject> Nodes(JsonObject document) => [.. document["nodes"]!.AsArray().OfType<JsonObject>()];

    private static string TypeOf(JsonObject node) => node["type"]!.GetValue<string>();

    private static string? Setting(JsonObject node, string name) => (node["params"] as JsonObject)?[name]?.ToString();

    private static JsonObject Edge(string from, string to) => new() { ["from"] = from, ["to"] = to };
}
