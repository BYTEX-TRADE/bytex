using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Core.Serialization;
using Xunit;

namespace DepthWedge.Tests;

public sealed class ConfigTests
{
    private const string Full = """
        {"strategyId":"DepthWedge-001","marketKey":"bx-market:v2/OKX/BTC-USDT-SWAP","depthLevels":1,"invertSignal":true,
         "windowMinutes":90,"horizonMinutes":45,"gateBps":30.5,"entryMode":"market","queueShield":false,"entryTtlMinutes":10,
         "maxHoldMinutes":240,"stopBps":40,"takeBps":0,"cooldownMinutes":30,"exitOnOpposite":false,"notionalFraction":0.5,
         "maxEntriesPerDay":3}
        """;

    private static DepthWedgeConfig? Parse(string json) => JsonSerializer.Deserialize<DepthWedgeConfig>(json, BytexJson.Strict);

    public static string Root
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "backtest.json")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new InvalidOperationException("backtest.json not found above the test directory.");
        }
    }

    [Fact]
    public void A_payload_with_every_field_deserialises()
    {
        DepthWedgeConfig c = Parse(Full)!;
        Assert.Equal((1, true, 90, 45, 30.5m, "market", false, 10), (c.DepthLevels, c.InvertSignal, c.WindowMinutes,
            c.HorizonMinutes, c.GateBps, c.EntryMode, c.QueueShield, c.EntryTtlMinutes));
        Assert.Equal((240, 40m, 0m, 30, false, 0.5m, 3), (c.MaxHoldMinutes, c.StopBps, c.TakeBps, c.CooldownMinutes,
            c.ExitOnOpposite, c.NotionalFraction, c.MaxEntriesPerDay));
        Assert.Equal("BTC-USDT-SWAP", c.MarketKey.Symbol.Value);
        c.Validate();
    }

    [Theory]
    [InlineData("\"depthLevel\":25")]
    [InlineData("\"gate\":28")]
    [InlineData("\"testnet\":true")]
    [InlineData("\"stopBPS_\":80")]
    [InlineData("\"takeProfitBps\":80")]
    [InlineData("\"leverage\":3")]
    public void An_unknown_field_is_refused(string extra) =>
        Assert.Throws<JsonException>(() => Parse(Full.Replace("\"maxEntriesPerDay\":3", "\"maxEntriesPerDay\":3," + extra, StringComparison.Ordinal)));

    public static TheoryData<string> Invalid => new()
    {
        "depthLevels=0", "depthLevels=2", "depthLevels=5", "depthLevels=26", "depthLevels=-1",
        "entryMode=\"limit\"", "entryMode=\"Market\"", "entryMode=\"\"", "entryMode=\"postonly\"",
        "windowMinutes=0", "windowMinutes=-1", "windowMinutes=1441", "horizonMinutes=14", "horizonMinutes=0", "horizonMinutes=721",
        "gateBps=-0.0001", "entryTtlMinutes=0", "entryTtlMinutes=-5", "maxHoldMinutes=0", "maxHoldMinutes=-1",
        "stopBps=0", "stopBps=-80", "takeBps=-1", "cooldownMinutes=-1", "notionalFraction=0", "notionalFraction=-0.1",
        "notionalFraction=1.0001", "maxEntriesPerDay=0", "maxEntriesPerDay=-6",
    };

    private static DepthWedgeConfig With(string assignment)
    {
        string[] parts = assignment.Split('=', 2);
        JsonObject json = JsonNode.Parse(Full)!.AsObject();
        json[parts[0]] = JsonNode.Parse(parts[1]);
        return Parse(json.ToJsonString())!;
    }

    [Theory]
    [MemberData(nameof(Invalid))]
    public void An_invalid_value_is_refused_by_validation_and_by_the_constructor(string assignment)
    {
        DepthWedgeConfig config = With(assignment);
        Assert.ThrowsAny<ArgumentException>(config.Validate);
        Assert.ThrowsAny<ArgumentException>(() => new DepthWedgeStrategy(config));
    }

    [Theory]
    [InlineData("depthLevels=25")]
    [InlineData("windowMinutes=1")]
    [InlineData("windowMinutes=1440")]
    [InlineData("horizonMinutes=15")]
    [InlineData("horizonMinutes=720")]
    [InlineData("gateBps=0")]
    [InlineData("cooldownMinutes=0")]
    [InlineData("notionalFraction=1")]
    [InlineData("entryMode=\"postOnly\"")]
    public void Boundary_values_are_accepted(string assignment) => With(assignment).Validate();

    [Theory]
    [InlineData("DepthLevels", "25")]
    [InlineData("InvertSignal", "False")]
    [InlineData("WindowMinutes", "120")]
    [InlineData("HorizonMinutes", "60")]
    [InlineData("GateBps", "28")]
    [InlineData("EntryMode", "postOnly")]
    [InlineData("QueueShield", "True")]
    [InlineData("EntryTtlMinutes", "5")]
    [InlineData("MaxHoldMinutes", "120")]
    [InlineData("StopBps", "80")]
    [InlineData("TakeBps", "80")]
    [InlineData("CooldownMinutes", "60")]
    [InlineData("ExitOnOpposite", "True")]
    [InlineData("NotionalFraction", "0.9")]
    [InlineData("MaxEntriesPerDay", "6")]
    public void Defaults_are_the_locked_values(string property, string expected) => Assert.Equal(expected,
        Convert.ToString(typeof(DepthWedgeConfig).GetProperty(property)!.GetValue(new DepthWedgeConfig()), System.Globalization.CultureInfo.InvariantCulture));

    private static JsonNode Backtest() => JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "backtest.json")))!;

    private static JsonArray Runs() => JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "configs", "falsification-runs.json")))!.AsArray();

    private static void CheckStrict(JsonNode node)
    {
        BacktestRunConfig run = node.Deserialize<BacktestRunConfig>(BytexJson.Strict)!;
        Assert.True(run.Engine.StopOnRuntimeModuleFault);
        Assert.False(run.ClosePositionsAtEnd);
        JsonNode strategy = Assert.Single(node["strategies"]!.AsArray())!;
        Assert.Equal("DepthWedge.DepthWedgeStrategy", (string?)strategy["name"]);
        DepthWedgeConfig config = strategy["payload"].Deserialize<DepthWedgeConfig>(BytexJson.Strict)!;
        config.Validate();
    }

    [Fact]
    public void The_committed_backtest_parses_strictly_with_the_locked_values()
    {
        JsonNode node = Backtest();
        CheckStrict(node);
        DepthWedgeConfig config = node["strategies"]![0]!["payload"].Deserialize<DepthWedgeConfig>(BytexJson.Strict)!;
        var locked = new DepthWedgeConfig { StrategyId = config.StrategyId, MarketKey = config.MarketKey };
        Assert.Equal(JsonSerializer.Serialize(locked, BytexJson.Options), JsonSerializer.Serialize(config, BytexJson.Options));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Each_declared_run_parses_strictly(int index) => CheckStrict(Runs()[index]!);

    private static List<string> Diff(JsonNode? a, JsonNode? b, string path)
    {
        if (a is JsonObject x && b is JsonObject y)
        {
            return [.. x.Select(p => p.Key).Union(y.Select(p => p.Key)).SelectMany(k => Diff(x[k], y[k], path + "." + k))];
        }

        if (a is JsonArray m && b is JsonArray n && m.Count == n.Count)
        {
            return [.. Enumerable.Range(0, m.Count).SelectMany(i => Diff(m[i], n[i], path + "." + i))];
        }

        return a?.ToJsonString() == b?.ToJsonString() ? [] : [$"{path}={b?.ToJsonString()}"];
    }

    [Theory]
    [InlineData(0, "depth-wedge-01-baseline", "")]
    [InlineData(1, "depth-wedge-02-ablation-l1-only", ".strategies.0.payload.depthLevels=1")]
    [InlineData(2, "depth-wedge-03-ablation-no-queueshield", ".strategies.0.payload.queueShield=false")]
    [InlineData(3, "depth-wedge-04-ablation-taker", ".strategies.0.payload.entryMode=\"market\"")]
    [InlineData(4, "depth-wedge-05-placebo-inverted-book", ".strategies.0.payload.invertSignal=true")]
    [InlineData(5, "depth-wedge-06-fee-stress", ".venues.0.fees={\"mode\":\"custom\",\"maker\":0.0003,\"taker\":0.0007}")]
    public void Each_run_differs_from_the_baseline_by_its_declared_field_only(int index, string runId, string change)
    {
        JsonArray runs = Runs();
        Assert.Equal(6, runs.Count);
        JsonNode run = runs[index]!;
        Assert.Equal(runId, (string?)run["engine"]!["runId"]);
        List<string> diff = Diff(runs[0], run, "");
        diff.RemoveAll(d => d.StartsWith(".engine.runId=", StringComparison.Ordinal));
        Assert.Equal(change.Length == 0 ? [] : [change], diff);
    }

    [Fact]
    public void The_baseline_run_is_the_committed_backtest_apart_from_its_id() =>
        Assert.All(Diff(Backtest(), Runs()[0], ""), d => Assert.StartsWith(".engine.runId=", d));
}
