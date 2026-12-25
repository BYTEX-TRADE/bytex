using System.Text.Json;
using Bytex.Cli.Tests.Support;
using Bytex.Live.Control;

namespace Bytex.Cli.Tests;

// Why: a `stop` over the control channel takes the same two flags as closePositionsOnStop and cancelOrdersOnStop, and
// a node shutting down waits for its venues to answer before it stops its strategies. The real executable is driven
// against a venue that answers half a second late.
public sealed class RunCommandControlStopTests
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_stop_that_asks_to_close_positions_waits_for_the_venue_to_answer_the_close()
    {
        using TempDirectory temp = new();
        string plugins = temp.Combine("plugins");
        Directory.CreateDirectory(plugins);
        foreach (string dll in (string[])["Bytex.Cli.Tests.dll", "xunit.core.dll", "xunit.abstractions.dll", "xunit.assert.dll"])
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, dll), Path.Combine(plugins, dll));
        }

        string config = temp.File("node.json", JsonSerializer.Serialize(new
        {
            tradingRuntime = new { moduleHostId = "TESTER-004", environment = "sandbox" },
            executionClients = new[] { new { factory = "SLOWVENUE", clientId = "SLOW-1", config = new { } } },
            strategies = new[]
            {
                new { providerId = "bytex.importable", name = typeof(BuyOnceStrategy).FullName, payload = new { strategyId = "BuyOnce-001" } },
            },
            heartbeatInterval = "00:00:00",
        }));
        string channel = "bytex-cli-" + Guid.NewGuid().ToString("N")[..8];
        Task<CliResult> run = CliRunner.RunAsync(
            ["--plugins", plugins, "run", "--config", config, "--control", channel, "--duration", "00:00:45"],
            timeout: TimeSpan.FromMinutes(3));

        await using (NodeControlClient client = await NodeControlClient.ConnectAsync(channel, _timeout))
        {
            using CancellationTokenSource limit = new(_timeout);
            await client.RequestStatusAsync();
            await foreach (ControlMessage message in client.ReadAsync(limit.Token))
            {
                if (message.Type is not ControlProtocol.Status)
                {
                    continue;
                }

                JsonElement status = message.Payload!.Value;
                if (status.GetProperty("running").GetBoolean() && status.GetProperty("positions").GetInt32() == 1)
                {
                    break;
                }

                await client.RequestStatusAsync();
            }

            await client.StopAsync(cancelOrders: true, closePositions: true);
        }

        CliResult result = await run;

        Assert.True(result.ExitCode == 0, result.AllOutput);
        Assert.Contains("Buy 0.10000 @ 30000.00", result.AllOutput, StringComparison.Ordinal);
        Assert.Contains("Sell 0.10000 @ 30000.00", result.AllOutput, StringComparison.Ordinal);
    }
}
