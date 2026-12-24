using System.Text.Json;
using Bytex.Adapters.Kraken;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Serialization;
using Bytex.Examples.Strategies;
using Bytex.Live;
using Bytex.Live.Sandbox;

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
    public void Every_shipped_example_loads_through_the_call_the_cli_makes(string relative) =>
        CheckExample(relative, File.ReadAllText(Path.Combine(Examples().FullName, relative)));

    internal static void CheckExample(string relative, string json)
    {

        // The shape decides the reader, the way the CLI decides it: a node configuration names its clients, a run
        // names its venues, a search names a run and the space to vary it in, a batch names the instruments it
        // sweeps and a reference backtest names what it expects. Community submissions include a saved run as well.
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (Path.GetFileName(relative).Equals("result.json", StringComparison.OrdinalIgnoreCase))
        {
            ValidateSavedResult(root);
            return;
        }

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

        Documents.Schema.StrategyDocument document = Documents.Schema.DocumentJson.Deserialize(json);
        Assert.False(string.IsNullOrWhiteSpace(document.Name), $"{relative} is a document with no name");
    }

    private static void ValidateSavedResult(JsonElement root)
    {
        static void Require(bool ok, string field)
        {
            if (!ok)
            {
                throw new JsonException($"Malformed saved backtest result: {field}.");
            }
        }

        static JsonElement Read(JsonElement value, string field, JsonValueKind kind)
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(field, out JsonElement entry) || entry.ValueKind != kind)
            {
                throw new JsonException($"Expected {field} ({kind}) in the saved backtest result.");
            }

            return entry;
        }

        static long Count(JsonElement value, string field)
        {
            Require(Read(value, field, JsonValueKind.Number).TryGetInt64(out long count) && count >= 0, field);
            return count;
        }

        // Record deserialization validates identifiers, prices, quantities and money. Missing constructor
        // arguments would otherwise become default values, so first require each non-optional field.
        static void ValidateRows<T>(JsonElement rows, params string[] fields)
        {
            foreach (JsonElement row in rows.EnumerateArray())
            {
                Require(row.ValueKind == JsonValueKind.Object, typeof(T).Name);
                foreach (string field in fields)
                {
                    Require(row.TryGetProperty(field, out JsonElement value) && value.ValueKind != JsonValueKind.Null &&
                        (value.ValueKind != JsonValueKind.String || !string.IsNullOrWhiteSpace(value.GetString())), field);
                }

                _ = row.Deserialize<T>(BytexJson.Options);
            }
        }

        foreach (string field in new[] { "runId", "moduleHostId" })
        {
            Require(!string.IsNullOrWhiteSpace(Read(root, field, JsonValueKind.String).GetString()), field);
        }

        foreach (string field in new[] { "runStarted", "runFinished", "backtestStart", "backtestEnd" })
        {
            Require(Read(root, field, JsonValueKind.Number).TryGetInt64(out _), field);
        }

        Require(Read(root, "elapsedSeconds", JsonValueKind.Number).TryGetDouble(out double seconds)
            && double.IsFinite(seconds) && seconds >= 0, "elapsedSeconds");
        Count(root, "iterations");
        Count(root, "totalEvents");
        Count(root, "totalOrders");

        JsonElement trades = Read(root, "trades", JsonValueKind.Object);
        long total = Count(trades, "totalPositions");
        long closed = Count(trades, "closedPositions");
        Require(Count(root, "totalPositions") == total && closed <= total && Count(trades, "openPositions") == total - closed,
            "position counts");
        Require((decimal)Count(trades, "winners") + Count(trades, "losers") + Count(trades, "breakeven") == closed,
            "closed trade counts");
        Require((decimal)Count(trades, "longPositions") + Count(trades, "shortPositions") == total, "direction counts");

        foreach (var currency in Read(root, "currencies", JsonValueKind.Array).EnumerateArray())
        {
            Require(!string.IsNullOrWhiteSpace(Read(currency, "currency", JsonValueKind.String).GetString()), "currency");
            foreach (string field in new[] { "startingBalance", "endingBalance", "totalPnl", "totalCommissions" })
            {
                Require(Read(currency, field, JsonValueKind.Number).TryGetDecimal(out _), field);
            }
        }

        foreach (var curve in Read(root, "equityCurves", JsonValueKind.Object).EnumerateObject())
        {
            Require(curve.Value.ValueKind == JsonValueKind.Array, curve.Name);
            ValidateRows<EquityPoint>(curve.Value, "timestamp", "equity");
        }

        Require(Read(root, "faultedStrategies", JsonValueKind.Array).EnumerateArray()
            .All(row => row.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(row.GetString())), "faultedStrategies");
        ValidateRows<OrderReportRow>(Read(root, "orders", JsonValueKind.Array),
            "clientOrderId", "strategyId", "marketKey", "side", "type", "quantity", "filledQuantity", "timeInForce",
            "status", "slippage", "createdTime", "tsLast");
        ValidateRows<FillReportRow>(Read(root, "fills", JsonValueKind.Array),
            "tradeId", "clientOrderId", "strategyId", "marketKey", "side", "lastQty", "lastPx", "commission", "liquiditySide", "eventTime");
        ValidateRows<PositionReportRow>(Read(root, "positions", JsonValueKind.Array),
            "positionId", "strategyId", "marketKey", "entrySide", "side", "quantity", "peakQuantity", "avgPxOpen",
            "realizedPnl", "realizedReturn", "tsOpened");
        ValidateRows<AccountReportRow>(Read(root, "accounts", JsonValueKind.Array),
            "accountId", "timestamp", "currency", "total", "locked", "free");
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

    [Fact]
    public void Kraken_sandbox_example_binds_public_btc_usd_spot_feed_to_local_sandbox_only()
    {
        string path = Path.Combine(Examples().FullName, "configs", "sandbox-kraken-ema-cross.json");
        TradingNodeConfig node = JsonSerializer.Deserialize<TradingNodeConfig>(File.ReadAllText(path), BytexJson.Options)!;
        Assert.Equal(TradingEnvironment.Sandbox, node.TradingRuntime.Environment);
        Assert.False(node.ReconcileOnStart);
        Assert.True(node.CancelOrdersOnStop);

        ClientEntry dataEntry = Assert.Single(node.DataClients);
        Assert.Equal(("KRAKEN", "KRAKEN"), (dataEntry.Factory, dataEntry.ClientId));
        KrakenDataClientConfig dataConfig = Assert.IsType<JsonElement>(dataEntry.Config).Deserialize<KrakenDataClientConfig>(BytexJson.Options)!;
        Assert.Equal(KrakenProductType.Spot, dataConfig.ProductType);
        Assert.True(string.IsNullOrEmpty(dataConfig.ApiKey));
        Assert.True(string.IsNullOrEmpty(dataConfig.ApiSecret));
        MarketKey expectedMarket = MarketKey.Parse("bx-market:v2/KRAKEN/BTC-USD");
        Assert.False(dataConfig.InstrumentProvider.LoadAll);
        Assert.Equal([expectedMarket], dataConfig.InstrumentProvider.LoadIds);

        ClientEntry execEntry = Assert.Single(node.ExecutionClients);
        Assert.Equal(("SANDBOX", "KRAKEN-SANDBOX"), (execEntry.Factory, execEntry.ClientId));
        SandboxExecutionClientConfig execConfig = Assert.IsType<JsonElement>(execEntry.Config).Deserialize<SandboxExecutionClientConfig>(BytexJson.Options)!;
        Assert.Equal("KRAKEN", execConfig.Venue);
        Assert.Equal(AccountType.Cash, execConfig.AccountType);
        Assert.Equal(["100000 USD", "1 BTC"], execConfig.StartingBalances);

        var strategyEntry = Assert.Single(node.Strategies);
        Assert.Equal(("bytex.importable", typeof(EmaCross).FullName), (strategyEntry.ProviderId, strategyEntry.Name));
        EmaCrossConfig strategyConfig = strategyEntry.Payload.Deserialize<EmaCrossConfig>(BytexJson.Options)!;
        Assert.Equal(expectedMarket, strategyConfig.MarketKey);
        Assert.Equal(CandleSeries.Parse("bx-candle:v2/KRAKEN/BTC-USD/minute/1/last/computed"), strategyConfig.CandleSeries);
        Assert.Equal(expectedMarket, strategyConfig.CandleSeries.MarketKey);
        Assert.Equal((5, 13, 0.01m), (strategyConfig.FastPeriod, strategyConfig.SlowPeriod, strategyConfig.TradeSize));
    }
}
