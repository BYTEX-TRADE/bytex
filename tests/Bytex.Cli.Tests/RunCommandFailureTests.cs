using System.Text.Json;
using Bytex.Cli.Tests.Support;

namespace Bytex.Cli.Tests;

// Issue #1421: expected startup/runtime failures in `bytex run` (venue HTTP refusals, missing credentials, rejected API
// keys) must exit non-zero with a clean diagnostic line naming what failed and where, without an unhandled exception or
// stack trace at the default log level.
public sealed class RunCommandFailureTests
{
    [Fact]
    public async Task Public_venue_refusal_451_prints_venue_request_and_status_without_unhandled_exception()
    {
        await using LoopbackServer venue = new(request => request.Path.StartsWith("/api/v3/exchangeInfo", StringComparison.Ordinal)
            ? StubResponse.Error(451, "{\"code\":0,\"msg\":\"Service unavailable from a restricted location\"}")
            : StubResponse.Error(404, "{}"));

        using TempDirectory temp = new();
        string config = temp.File("node.json", JsonSerializer.Serialize(new
        {
            tradingRuntime = new { moduleHostId = "SANDBOX-001", environment = "sandbox" },
            dataClients = new[]
            {
                new
                {
                    factory = "BINANCE",
                    clientId = "BINANCE-DATA",
                    config = new { accountType = "spot", baseUrlHttp = venue.HttpBase, baseUrlWs = venue.WsBase, instrumentProvider = new { loadAll = true } },
                },
            },
            executionClients = new[]
            {
                new
                {
                    factory = "SANDBOX",
                    clientId = "BINANCE-SANDBOX",
                    config = new { venue = "BINANCE", startingBalances = new[] { "10000 USDT" } },
                },
            },
            heartbeatInterval = "00:00:00",
        }));

        CliResult result = await CliRunner.RunAsync(["run", "--config", config, "--duration", "00:00:05"], timeout: TimeSpan.FromMinutes(2));

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("BINANCE", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/api/v3/exchangeInfo", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("451", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled exception", result.AllOutput, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("   at Bytex.", result.AllOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_credential_prints_venue_and_variable_without_unhandled_exception()
    {
        using TempDirectory temp = new();
        string config = temp.File("node.json", JsonSerializer.Serialize(new
        {
            tradingRuntime = new { moduleHostId = "LIVE-001", environment = "live" },
            executionClients = new[]
            {
                new { factory = "BYBIT", clientId = "BYBIT", config = new { productType = "linear" } },
            },
            heartbeatInterval = "00:00:00",
        }));

        CliResult result = await CliRunner.RunAsync(["run", "--config", config, "--duration", "00:00:05"], timeout: TimeSpan.FromMinutes(2));

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("BYBIT", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("BYBIT_API_KEY", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled exception", result.AllOutput, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("   at Bytex.", result.AllOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rejected_venue_api_key_prints_venue_and_reason_without_unhandled_exception()
    {
        await using LoopbackServer venue = new(request =>
        {
            if (request.Path.StartsWith("/api/v3/exchangeInfo", StringComparison.Ordinal))
            {
                return StubResponse.Json("{\"symbols\":[]}");
            }

            if (request.Path.StartsWith("/api/v3/time", StringComparison.Ordinal))
            {
                return StubResponse.Json("{\"serverTime\":1700000000000}");
            }

            if (request.Path.StartsWith("/api/v3/account", StringComparison.Ordinal) || request.Path.StartsWith("/api/v3/userDataStream", StringComparison.Ordinal))
            {
                return StubResponse.Error(401, "{\"code\":-2015,\"msg\":\"Invalid API-key, IP, or permissions for action.\"}");
            }

            return StubResponse.Error(404, "{}");
        });

        using TempDirectory temp = new();
        string config = temp.File("node.json", JsonSerializer.Serialize(new
        {
            tradingRuntime = new { moduleHostId = "LIVE-002", environment = "live" },
            executionClients = new[]
            {
                new { factory = "BINANCE", clientId = "BINANCE", config = new { accountType = "spot", baseUrlHttp = venue.HttpBase, baseUrlWs = venue.WsBase } },
            },
            heartbeatInterval = "00:00:00",
        }));

        string envFile = temp.File("keys.env", "BINANCE_API_KEY=bad-key\nBINANCE_API_SECRET=bad-secret\n");
        CliResult result = await CliRunner.RunAsync(["run", "--config", config, "--env-file", envFile, "--duration", "00:00:05"], timeout: TimeSpan.FromMinutes(2));

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("BINANCE", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("401", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled exception", result.AllOutput, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("   at Bytex.", result.AllOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Debug_log_level_retains_stack_trace_on_failure()
    {
        await using LoopbackServer venue = new(request => request.Path.StartsWith("/api/v3/exchangeInfo", StringComparison.Ordinal)
            ? StubResponse.Error(451, "{\"code\":0,\"msg\":\"Service unavailable from a restricted location\"}")
            : StubResponse.Error(404, "{}"));

        using TempDirectory temp = new();
        string config = temp.File("node.json", JsonSerializer.Serialize(new
        {
            tradingRuntime = new { moduleHostId = "SANDBOX-002", environment = "sandbox" },
            dataClients = new[]
            {
                new
                {
                    factory = "BINANCE",
                    clientId = "BINANCE-DATA",
                    config = new { accountType = "spot", baseUrlHttp = venue.HttpBase, baseUrlWs = venue.WsBase, instrumentProvider = new { loadAll = true } },
                },
            },
            heartbeatInterval = "00:00:00",
        }));

        CliResult result = await CliRunner.RunAsync(["--log-level", "Debug", "run", "--config", config, "--duration", "00:00:05"], timeout: TimeSpan.FromMinutes(2));

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("   at Bytex.", result.AllOutput, StringComparison.Ordinal);
    }
}
