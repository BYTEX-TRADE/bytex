using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RebalancePremium.Tool;

/// <summary>
/// Derives every comparison run from backtest.json, so no run of the study can differ from the submitted one in
/// anything but the settings named here.
/// </summary>
internal static class Study
{
    public const string HoldoutStart = "2024-01-01T00:00:00Z";

    /// <summary>The rungs of the ablation, lowest first, as the strategy names them.</summary>
    public static readonly IReadOnlyList<string> Layers = ["drift", "rebalance", "collapseGuard", "inverseVolatility", "volatilityTarget", "drawdownBrake"];

    /// <summary>One setting moved at a time, on the development years only.</summary>
    public static readonly IReadOnlyList<(string Key, JsonNode[] Values)> Neighbours =
    [
        ("basketSize", [8, 10]),
        ("band", [0.10m, 0.50m]),
        ("minTrade", [0.005m, 0.02m]),
        ("volatilityDays", [30, 90]),
        ("maxWeight", [0.10m, 0.15m]),
        ("volatilityTarget", [0.20m, 0.30m]),
        ("guardDrop", [0.4m, 0.6m]),
        ("brakeDrawdown", [0.15m, 0.25m]),
        ("trendDays", [100, 150]),
    ];

    public static void Write(string backtest, string directory)
    {
        Directory.CreateDirectory(directory);
        string source = File.ReadAllText(backtest);
        Save("ablation", Layers.Select(layer => Run(source, $"ablation-{layer}", run => Payload(run)["layer"] = layer)));

        List<JsonNode> robustness = [.. Neighbours.SelectMany(n => n.Values.Select(v => Run(source, $"dev-{n.Key}-{v.ToJsonString()}", run =>
        {
            Payload(run)[n.Key] = v.DeepClone();
            run["end"] = HoldoutStart;
        })))];
        robustness.AddRange(new[] { 0.10m, 0.50m, 1m }.Select(band => Run(source, $"dev-rebalance-band-{band}", run =>
        {
            Payload(run)["layer"] = Layers[1];
            Payload(run)["band"] = band;
            run["end"] = HoldoutStart;
        })));
        foreach (string layer in new[] { Layers[0], Layers[1], Layers[^1] })
        {
            robustness.Add(Run(source, $"stress-fees-{layer}", run =>
            {
                Payload(run)["layer"] = layer;
                JsonNode fees = run["venues"]![0]!["fees"]!;
                fees["maker"] = fees["maker"]!.GetValue<decimal>() * 2m;
                fees["taker"] = fees["taker"]!.GetValue<decimal>() * 2m;
            }));
            robustness.Add(Run(source, $"stress-market-{layer}", run =>
            {
                Payload(run)["layer"] = layer;
                Payload(run)["execution"] = "market";
            }));
        }

        robustness.Add(Run(source, "check-cash", run => run["venues"]![0]!["accountType"] = "cash", keepLimits: true));
        Save("robustness", robustness);

        void Save(string name, IEnumerable<JsonNode> runs) =>
            File.WriteAllText(Path.Combine(directory, name + ".json"), new JsonArray([.. runs]).ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static JsonNode Run(string source, string id, Action<JsonNode> change, bool keepLimits = false)
    {
        JsonNode run = JsonNode.Parse(source)!;
        run["engine"]!["runId"] = id;
        if (!keepLimits)
        {
            // The kill switch would end the drift run in its first bear market and leave nothing to compare.
            run["engine"]!["tradingRuntime"]!["orderPolicy"]!.AsObject().Remove("limits");
        }

        change(run);
        return run;
    }

    private static JsonNode Payload(JsonNode run) => run["strategies"]![0]!["payload"]!;

    /// <summary>The run ids of every study file that was written, in order.</summary>
    public static IEnumerable<string> RunIds(string directory) => new[] { "ablation", "robustness" }
        .Select(name => Path.Combine(directory, name + ".json"))
        .Where(File.Exists)
        .SelectMany(path => JsonNode.Parse(File.ReadAllText(path))!.AsArray().Select(run => run!["engine"]!["runId"]!.GetValue<string>()));

    public static IReadOnlyList<(DateOnly From, string[] Members)> Universe(string backtest) =>
        [.. Payload(JsonNode.Parse(File.ReadAllText(backtest))!)["universe"]!.AsArray().Select(p =>
            (DateOnly.ParseExact(p!["from"]!.GetValue<string>(), "yyyy-MM-dd", CultureInfo.InvariantCulture), p["members"]!.AsArray().Select(m => m!.GetValue<string>()).ToArray()))];
}
