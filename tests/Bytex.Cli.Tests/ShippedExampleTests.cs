using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Live;

namespace Bytex.Cli.Tests;

// Why: examples/configs/live-bybit-ema-cross.json - the only live example shipped - could not be loaded at all for
// as long as maxNotionalPerOrder existed, because an instrument-keyed option would not deserialise. Nothing caught
// it because every other test builds its configuration in C#, so no test had ever read a file a user reads. A
// shipped example is the first thing anybody runs and the last thing anybody tested.
//
// These tests load every example through the same call the CLI makes. They do not run anything: what is pinned is
// that somebody who copies a shipped file gets past the first line.
public sealed class ShippedExampleTests
{
    /// <summary>The repository's examples directory, found from the test binary rather than a hard-coded path.</summary>
    private static DirectoryInfo Examples()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "examples", "configs")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return new DirectoryInfo(Path.Combine(dir!.FullName, "examples"));
    }

    /// <summary>
    /// Every JSON file a user would find in the examples folder of a release, which is not every JSON file on disk:
    /// a built checkout has the compiler's own files under bin and obj, and those ship to nobody.
    /// </summary>
    private static IEnumerable<string> ShippedJson()
    {
        DirectoryInfo root = Examples();
        foreach (FileInfo file in root.GetFiles("*.json", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root.FullName, file.FullName).Replace(Path.DirectorySeparatorChar, '/');
            if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal))
            {
                continue;
            }

            yield return relative;
        }
    }

    public static TheoryData<string> ConfigFiles()
    {
        TheoryData<string> data = new();
        foreach (string relative in ShippedJson())
        {
            data.Add(relative);
        }

        return data;
    }

    [Fact]
    public void There_are_examples_to_check()
    {
        // A folder that quietly emptied would turn every test below into a pass.
        Assert.NotEmpty(ConfigFiles());
    }

    [Theory]
    [MemberData(nameof(ConfigFiles))]
    public void Every_shipped_example_loads_through_the_call_the_cli_makes(string relative)
    {
        string json = File.ReadAllText(Path.Combine(Examples().FullName, relative));
        LoadShippedExample(relative, json);
    }

    [Fact]
    public void A_saved_backtest_result_json_is_accepted_as_a_shipped_example()
    {
        BacktestResult result = new()
        {
            RunId = "community-sample-run",
            ModuleHostId = new ModuleHostId("BACKTESTER-001"),
            Elapsed = TimeSpan.FromSeconds(1),
            Iterations = 10,
            TotalEvents = 2,
            TotalOrders = 1,
            TotalPositions = 1,
            Currencies = [],
            Trades = new TradeStatistics(1, 1, 0, 1, 0, 0, 1m, 10m, 0m, 10m, 0m, 0.01m, TimeSpan.FromMinutes(5), 1, 0),
            EquityCurves = new Dictionary<Currency, IReadOnlyList<EquityPoint>>(),
            Orders = [],
            Fills = [],
            Positions = [],
            Accounts = [],
            Funding = [],
            Liquidations = [],
            ModuleCharges = [],
            Simulation = [],
            Applied = [],
            MarginSources = [],
            Leverages = [],
            Participation = new ParticipationSummary(null, 0, 0m),
        };

        string json = ReportWriter.ToJson(result);
        LoadShippedExample("community/sample/result.json", json);

        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.Equal("community-sample-run", doc.RootElement.GetProperty("runId").GetString());
    }

    [Fact]
    public void A_malformed_backtest_result_json_fails_validation()
    {
        const string incomplete = """
            {
              "runId": "broken-run",
              "currencies": [],
              "trades": {}
            }
            """;

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => LoadShippedExample("community/sample/result.json", incomplete));
    }

    [Fact]
    public void A_malformed_strategy_document_still_fails_loading()
    {
        const string unknownProperty = """
            {
              "schemaVersion": "2.0",
              "name": "Broken",
              "unexpectedField": true
            }
            """;

        const string strayRunId = """
            {
              "runId": "not-a-full-result"
            }
            """;

        Assert.Throws<JsonException>(() => LoadShippedExample("community/sample/strategy.json", unknownProperty));
        Assert.Throws<JsonException>(() => LoadShippedExample("community/sample/strategy.json", strayRunId));
    }

    private static void LoadShippedExample(string relative, string json)
    {
        // The shape decides the reader, the way the CLI decides it: a node configuration names its clients, a run
        // names its venues, a search names a run and the space to vary it in, a batch names the instruments it
        // sweeps, a reference backtest names what it expects, a saved backtest result reports runId, currencies and
        // trades, and anything else in the folder is a strategy document.
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        if (root.ValueKind == JsonValueKind.Array)
        {
            List<BacktestRunConfig?> runs = root.EnumerateArray()
                .Select(e => JsonSerializer.Deserialize<BacktestRunConfig>(e.GetRawText(), BytexJson.Options))
                .ToList();
            Assert.All(runs, r => Assert.NotNull(r));
            return;
        }

        if (root.TryGetProperty("executionClients", out _))
        {
            Assert.NotNull(JsonSerializer.Deserialize<TradingNodeConfig>(json, BytexJson.Options));
            return;
        }

        if (root.TryGetProperty("run", out _) && root.TryGetProperty("space", out _))
        {
            BacktestSearchConfig? search = JsonSerializer.Deserialize<BacktestSearchConfig>(json, BytexJson.Options);
            Assert.NotNull(search);

            // Read is not enough for a search: a space that cannot be drawn from reads perfectly well and refuses the
            // moment anybody runs it, and an objective naming a figure no run reports does the same.
            BacktestSearchPlanner.Validate(search!);
            Assert.NotNull(search!.Objective);
            Assert.NotNull(search.Objective!.Fitness());
            Assert.NotEmpty(BacktestSearchPlanner.FirstGeneration(search, new Random(search.Seed)));
            return;
        }

        if (root.TryGetProperty("run", out _) && root.TryGetProperty("instruments", out _))
        {
            Assert.NotNull(JsonSerializer.Deserialize<BacktestBatchConfig>(json, BytexJson.Options));
            return;
        }

        if (root.TryGetProperty("venues", out _))
        {
            Assert.NotNull(JsonSerializer.Deserialize<BacktestRunConfig>(json, BytexJson.Options));
            return;
        }

        if (root.TryGetProperty("expect", out _))
        {
            // A reference backtest has its own tests to run it; all that is asked here is that it names a document.
            Assert.True(
                root.TryGetProperty("document", out _) || root.TryGetProperty("documentPath", out _),
                $"{relative} expects results but names no document");
            return;
        }

        if (root.TryGetProperty("runId", out JsonElement runId)
            && root.TryGetProperty("currencies", out JsonElement currencies)
            && root.TryGetProperty("trades", out JsonElement trades))
        {
            Assert.Equal(JsonValueKind.String, runId.ValueKind);
            Assert.False(string.IsNullOrWhiteSpace(runId.GetString()), $"{relative} is a backtest result with no runId");
            Assert.True(
                root.TryGetProperty("moduleHostId", out JsonElement moduleHostId)
                && moduleHostId.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(moduleHostId.GetString()),
                $"{relative} is a backtest result with no moduleHostId");
            Assert.Equal(JsonValueKind.Array, currencies.ValueKind);
            Assert.Equal(JsonValueKind.Object, trades.ValueKind);
            AssertPropertyKind(root, "equityCurves", JsonValueKind.Object, relative);
            AssertPropertyKind(root, "orders", JsonValueKind.Array, relative);
            AssertPropertyKind(root, "fills", JsonValueKind.Array, relative);
            AssertPropertyKind(root, "positions", JsonValueKind.Array, relative);
            AssertPropertyKind(root, "accounts", JsonValueKind.Array, relative);
            AssertPropertyKind(root, "iterations", JsonValueKind.Number, relative);
            AssertPropertyKind(root, "totalOrders", JsonValueKind.Number, relative);
            AssertPropertyKind(root, "totalPositions", JsonValueKind.Number, relative);
            AssertPropertyKind(root, "elapsedSeconds", JsonValueKind.Number, relative);
            AssertPropertyKind(root, "participation", JsonValueKind.Object, relative);
            return;
        }

        Documents.Schema.StrategyDocument document = Documents.Schema.DocumentJson.Deserialize(json);
        Assert.False(string.IsNullOrWhiteSpace(document.Name), $"{relative} is a document with no name");
    }

    private static void AssertPropertyKind(JsonElement root, string name, JsonValueKind expected, string relative)
    {
        Assert.True(
            root.TryGetProperty(name, out JsonElement value) && value.ValueKind == expected,
            $"{relative} is a backtest result missing required {expected.ToString().ToLowerInvariant()} property '{name}'");
    }

    [Fact]
    public void Every_shipped_node_example_survives_a_round_trip()
    {
        // Reading is half of it. A configuration the engine can read and not write back is one no tool can edit, and
        // the defect that started this was in the writing direction of the same converter.
        foreach (string relative in ShippedJson())
        {
            string json = File.ReadAllText(Path.Combine(Examples().FullName, relative));
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("executionClients", out _))
            {
                continue;
            }

            TradingNodeConfig node = JsonSerializer.Deserialize<TradingNodeConfig>(json, BytexJson.Options)!;
            string written = JsonSerializer.Serialize(node, BytexJson.Options);
            TradingNodeConfig again = JsonSerializer.Deserialize<TradingNodeConfig>(written, BytexJson.Options)!;

            // Not "it came back" - "it came back the same". A round trip that silently drops an option is what a
            // dictionary key nobody taught to be a property name looked like from the outside.
            Assert.Equal(written, JsonSerializer.Serialize(again, BytexJson.Options));
            Assert.Equal(node.TradingRuntime.ModuleHostId, again.TradingRuntime.ModuleHostId);
            Assert.Equal(
                node.ExecutionClients.Select(c => (c.Factory, c.ClientId)),
                again.ExecutionClients.Select(c => (c.Factory, c.ClientId)));
            Assert.Equal(
                node.DataClients.Select(c => (c.Factory, c.ClientId)),
                again.DataClients.Select(c => (c.Factory, c.ClientId)));
        }
    }
}
