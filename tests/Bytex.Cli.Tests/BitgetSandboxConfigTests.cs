using System.Text.Json;
using Bytex.Adapters.Bitget;
using Bytex.Core.Model;
using Bytex.Core.Serialization;
using Bytex.Live;

namespace Bytex.Cli.Tests;

/// <summary>
/// Offline verification that examples/configs/sandbox-bitget-ema-cross.json binds cleanly
/// to the public Bitget spot market-data adapter, local SANDBOX cash execution client, and EmaCross strategy.
/// </summary>
public sealed class BitgetSandboxConfigTests
{
    private static string ConfigPath()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "examples", "configs", "sandbox-bitget-ema-cross.json")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "examples", "configs", "sandbox-bitget-ema-cross.json");
    }

    [Fact]
    public void Bitget_sandbox_example_loads_strictly_with_public_spot_data_and_local_sandbox_execution()
    {
        string json = File.ReadAllText(ConfigPath());
        TradingNodeConfig? node = JsonSerializer.Deserialize<TradingNodeConfig>(json, BytexJson.Strict);
        Assert.NotNull(node);

        Assert.Equal(TradingEnvironment.Sandbox, node!.TradingRuntime.Environment);
        Assert.False(node.ReconcileOnStart);
        Assert.True(node.CancelOrdersOnStop);

        var dataClient = Assert.Single(node.DataClients);
        Assert.Equal("BITGET", dataClient.Factory);
        Assert.Equal("BITGET", dataClient.ClientId);
        JsonElement dataCfg = Assert.IsType<JsonElement>(dataClient.Config);
        BitgetDataClientConfig? bitgetData = JsonSerializer.Deserialize<BitgetDataClientConfig>(dataCfg.GetRawText(), BytexJson.Strict);
        Assert.NotNull(bitgetData);
        Assert.Equal(BitgetProductType.Spot, bitgetData!.ProductType);
        Assert.Contains(bitgetData.InstrumentProvider.LoadIds, id => id.Value == "bx-market:v2/BITGET/BTCUSDT");

        var execClient = Assert.Single(node.ExecutionClients);
        Assert.Equal("SANDBOX", execClient.Factory);
        Assert.Equal("BITGET-SANDBOX", execClient.ClientId);
        JsonElement execCfg = Assert.IsType<JsonElement>(execClient.Config);
        Assert.Equal("BITGET", execCfg.GetProperty("venue").GetString());
        Assert.Equal("cash", execCfg.GetProperty("accountType").GetString());

        var strategy = Assert.Single(node.Strategies);
        Assert.Equal("Bytex.Examples.Strategies.EmaCross", strategy.Name);
        Assert.Equal("bx-market:v2/BITGET/BTCUSDT", strategy.Payload.GetProperty("marketKey").GetString());
        Assert.Equal("bx-candle:v2/BITGET/BTCUSDT/minute/1/last/computed", strategy.Payload.GetProperty("candleSeries").GetString());
        Assert.Equal(5, strategy.Payload.GetProperty("fastPeriod").GetInt32());
        Assert.Equal(13, strategy.Payload.GetProperty("slowPeriod").GetInt32());
    }
}
