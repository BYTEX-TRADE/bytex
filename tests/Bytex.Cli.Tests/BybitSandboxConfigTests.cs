using System.Globalization;
using System.Text.Json;
using Bytex.Adapters.Bybit;
using Bytex.Cli.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Serialization;
using Bytex.Live;
using Bytex.Live.Sandbox;

namespace Bytex.Cli.Tests;

// Pins the Bybit spot sandbox example configuration and enforces uniform sandbox safety invariants
// across every shipped examples/configs/sandbox-*.json file.
public sealed class BybitSandboxConfigTests
{
    [Fact]
    public void Bybit_sandbox_config_matches_the_spot_ema_cross_contract()
    {
        string path = RepoRoot.Combine("examples", "configs", "sandbox-bybit-ema-cross.json");
        Assert.True(File.Exists(path), $"missing {path}");

        string json = File.ReadAllText(path);
        TradingNodeConfig? config = JsonSerializer.Deserialize<TradingNodeConfig>(json, BytexJson.Options);
        Assert.NotNull(config);

        Assert.Equal("SANDBOX-001", config!.TradingRuntime.ModuleHostId.Value);
        Assert.Equal(TradingEnvironment.Sandbox, config.TradingRuntime.Environment);
        Assert.False(config.TradingRuntime.LoadState);
        Assert.False(config.TradingRuntime.SaveState);
        Assert.False(config.ReconcileOnStart);
        Assert.True(config.CancelOrdersOnStop);
        Assert.False(config.ClosePositionsOnStop);
        Assert.Equal(TimeSpan.FromMinutes(1), config.HeartbeatInterval);

        ClientEntry dataEntry = Assert.Single(config.DataClients);
        Assert.Equal("BYBIT", dataEntry.Factory);
        Assert.Equal("BYBIT", dataEntry.ClientId);
        Assert.NotNull(dataEntry.Config);
        JsonElement dataConfigElement = Assert.IsType<JsonElement>(dataEntry.Config);
        BybitDataClientConfig? dataConfig = dataConfigElement.Deserialize<BybitDataClientConfig>(BytexJson.Options);
        Assert.NotNull(dataConfig);
        Assert.Equal(BybitProductType.Spot, dataConfig!.ProductType);
        Assert.Null(dataConfig.ApiKey);
        Assert.Null(dataConfig.ApiSecret);
        Assert.Equal(["bx-market:v2/BYBIT/BTCUSDT"], dataConfig.InstrumentProvider.LoadIds.Select(id => id.Value));

        ClientEntry execEntry = Assert.Single(config.ExecutionClients);
        Assert.Equal("SANDBOX", execEntry.Factory);
        Assert.Equal("BYBIT-SANDBOX", execEntry.ClientId);
        Assert.NotNull(execEntry.Config);
        JsonElement execConfigElement = Assert.IsType<JsonElement>(execEntry.Config);
        SandboxExecutionClientConfig? execConfig = execConfigElement.Deserialize<SandboxExecutionClientConfig>(BytexJson.Options);
        Assert.NotNull(execConfig);
        Assert.Equal("BYBIT", execConfig!.Venue);
        Assert.Equal(AccountType.Cash, execConfig.AccountType);
        Assert.Equal(["100000 USDT", "1 BTC"], execConfig.StartingBalances);

        Bytex.Core.Plugins.StrategyDefinition strategy = Assert.Single(config.Strategies);
        Assert.Equal("bytex.importable", strategy.ProviderId);
        Assert.Equal("Bytex.Examples.Strategies.EmaCross", strategy.Name);
        JsonElement payload = strategy.Payload;
        Assert.Equal("EmaCross-001", payload.GetProperty("strategyId").GetString());
        Assert.Equal("bx-market:v2/BYBIT/BTCUSDT", payload.GetProperty("marketKey").GetString());
        Assert.Equal("bx-candle:v2/BYBIT/BTCUSDT/minute/1/last/computed", payload.GetProperty("candleSeries").GetString());
        Assert.Equal(5, payload.GetProperty("fastPeriod").GetInt32());
        Assert.Equal(13, payload.GetProperty("slowPeriod").GetInt32());
        Assert.Equal(0.01m, payload.GetProperty("tradeSize").GetDecimal());
    }

    [Fact]
    public void Every_sandbox_config_is_keyless_sandbox_only_and_culture_invariant()
    {
        string configsDir = RepoRoot.Combine("examples", "configs");
        string[] sandboxFiles = Directory.GetFiles(configsDir, "sandbox-*.json", SearchOption.TopDirectoryOnly);
        Assert.True(sandboxFiles.Length >= 3, $"expected at least 3 sandbox configs, found {sandboxFiles.Length}");
        Assert.Contains(sandboxFiles, f => Path.GetFileName(f) == "sandbox-bybit-ema-cross.json");

        foreach (string file in sandboxFiles)
        {
            string json = File.ReadAllText(file);
            TradingNodeConfig invariant = JsonSerializer.Deserialize<TradingNodeConfig>(json, BytexJson.Options)!;
            string invariantRoundTrip = JsonSerializer.Serialize(invariant, BytexJson.Options);

            Assert.Equal(TradingEnvironment.Sandbox, invariant.TradingRuntime.Environment);
            Assert.False(invariant.ReconcileOnStart, $"{file} should not reconcile against live exchange state in sandbox mode");

            ClientEntry dataClient = Assert.Single(invariant.DataClients);
            ClientEntry execClient = Assert.Single(invariant.ExecutionClients);
            Assert.Equal("SANDBOX", execClient.Factory);

            JsonElement execElement = Assert.IsType<JsonElement>(execClient.Config);
            SandboxExecutionClientConfig sandboxExec = execElement.Deserialize<SandboxExecutionClientConfig>(BytexJson.Options)!;
            Assert.Equal(dataClient.Factory, sandboxExec.Venue);

            JsonElement dataElement = Assert.IsType<JsonElement>(dataClient.Config);
            string rawDataConfig = dataElement.GetRawText();
            Assert.DoesNotContain("\"apiKey\"", rawDataConfig, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"apiSecret\"", rawDataConfig, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"privateKey\"", rawDataConfig, StringComparison.OrdinalIgnoreCase);

            // Round-trip invariance under a comma-decimal culture (round-tripping the serialized form
            // preserves the generated instanceId so the byte comparison isolates culture behavior).
            CultureInfo previous = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
                comma.NumberFormat.NumberDecimalSeparator = ",";
                comma.NumberFormat.NumberGroupSeparator = ".";
                comma.NumberFormat.NegativeSign = "~";
                CultureInfo.CurrentCulture = comma;

                TradingNodeConfig underComma = JsonSerializer.Deserialize<TradingNodeConfig>(invariantRoundTrip, BytexJson.Options)!;
                string commaRoundTrip = JsonSerializer.Serialize(underComma, BytexJson.Options);
                Assert.Equal(invariantRoundTrip, commaRoundTrip);
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }
    }
}
