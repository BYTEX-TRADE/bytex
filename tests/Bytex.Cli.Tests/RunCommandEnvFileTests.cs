using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bytex.Cli.Tests.Support;
using Bytex.Live.Control;

namespace Bytex.Cli.Tests;

// Why: `bytex run --env-file` is how venue credentials reach a live node. The parsing rules documented in
// docs/getting-started/cli.md (comments, blank lines, `export `, quotes) decide which key signs real orders,
// and the promise that names and values are never logged is a security property.
// The loader is internal, so it is observed from outside: the node is pointed at a stub venue on 127.0.0.1
// and the credentials it actually uses are read from the request headers and verified through the signatures.
public sealed class RunCommandEnvFileTests
{
    // `--duration` starts counting before the node connects, and a node cancelled while it is still starting exits
    // with an error. How long a start takes depends on the machine and on what else it is running, so a run that was
    // cut short is repeated with more time against a fresh stub venue; the assertions are made on the run that came up.
    private static readonly string[] RunTimes = ["00:00:03", "00:00:15", "00:01:00"];

    private sealed record NodeRun(StubVenues Venues, CliResult Result) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Venues.DisposeAsync();
    }

    private static async Task<NodeRun> RunNodeAsync(
        TempDirectory temp,
        Func<StubVenues, string> nodeConfig,
        string envFileContent,
        string[]? globalOptions = null,
        string configFlag = "--config",
        IReadOnlyDictionary<string, string>? environment = null,
        string expectedKey = "key=with=equals-0005",
        string expectedSecret = "double quoted secret 0002",
        bool refuseStream = false)
    {
        for (int attempt = 0; ; attempt++)
        {
            StubVenues venues = new();
            bool retained = false;
            try
            {
                string config = temp.File("node.json", nodeConfig(venues));
                string envFile = temp.File("keys.env", envFileContent);
                Task<WsSession?> subscription = venues.AnswerSpotAsync(expectedKey, expectedSecret, refuseStream);
                CliResult result = await CliRunner.RunAsync(
                    [.. globalOptions ?? [], "run", configFlag, config, "--env-file", envFile, "--duration", RunTimes[attempt]],
                    environment: environment,
                    timeout: TimeSpan.FromMinutes(3));

                bool cutShort = result.ExitCode != 0 && !result.StdOut.Contains("Trading node TESTER-001 running", StringComparison.Ordinal);
                WsSession? session = await subscription;
                if (cutShort && (!refuseStream || session is null) && attempt < RunTimes.Length - 1)
                {
                    continue;
                }

                Assert.NotNull(session);
                await session.Completion.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.NotEmpty(venues.Server.RequestsTo("/api/v3/time"));
                Assert.Empty(venues.Server.RequestsTo("/api/v3/userDataStream"));
                retained = true;
                return new NodeRun(venues, result);
            }
            finally
            {
                if (!retained)
                {
                    await venues.DisposeAsync();
                }
            }
        }
    }

    private sealed class StubVenues : IAsyncDisposable
    {
        public StubVenues()
        {
            Server = new LoopbackServer(Handle);
        }

        public LoopbackServer Server { get; }

        private static StubResponse Handle(RecordedRequest request) => request.Path switch
        {
            "/api/v3/exchangeInfo" => StubResponse.Json("{\"symbols\":[]}"),
            "/api/v3/account" => StubResponse.Json("{\"balances\":[{\"asset\":\"USDT\",\"free\":\"100.0\",\"locked\":\"0.0\"}]}"),
            "/api/v3/time" => StubResponse.Json(JsonSerializer.Serialize(new { serverTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() })),
            "/api/v3/openOrders" => StubResponse.Json("[]"),
            _ when request.Path.StartsWith("/v5/", StringComparison.Ordinal) => StubResponse.Json("{\"retCode\":0,\"retMsg\":\"OK\",\"result\":{\"list\":[],\"nextPageCursor\":\"\"}}"),
            _ => StubResponse.Error(404, "{}"),
        };

        public async Task<WsSession?> AnswerSpotAsync(string key, string secret, bool refuse)
        {
            try
            {
                WsSession socket;
                do
                {
                    socket = await Server.NextSessionAsync();
                }
                while (socket.Path != "/ws-api/v3");

                using JsonDocument doc = JsonDocument.Parse(await socket.ReceiveTextAsync());
                var root = doc.RootElement;
                long id = root.GetProperty("id").GetInt64();
                Assert.True(id > 0);
                Assert.Equal("userDataStream.subscribe.signature", root.GetProperty("method").GetString());
                var args = root.GetProperty("params");
                Assert.Equal(key, args.GetProperty("apiKey").GetString());
                Assert.Equal(5000, args.GetProperty("recvWindow").GetInt32());
                long timestamp = args.GetProperty("timestamp").GetInt64();
                Assert.True(timestamp > 0);
                string payload = FormattableString.Invariant($"apiKey={key}&recvWindow=5000&timestamp={timestamp}");
                string signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload)));
                Assert.Equal(signature, args.GetProperty("signature").GetString());
                string reply = refuse
                    ? JsonSerializer.Serialize(new { id, status = 403 })
                    : JsonSerializer.Serialize(new { id, status = 200, result = new { subscriptionId = 7 } });
                await socket.SendTextAsync(reply);
                return socket;
            }
            catch (Exception ex) when (ex is System.Threading.Channels.ChannelClosedException or OperationCanceledException or System.Net.WebSockets.WebSocketException)
            {
                // A short --duration can stop the node during startup. A completed run always requires an acknowledgement.
                return null;
            }
        }

        public string NodeConfig(string binanceExecExtra = "") => $$"""
            {
              "tradingRuntime": { "moduleHostId": "TESTER-001", "environment": "live" },
              "dataClients": [
                { "factory": "BINANCE", "clientId": "BINANCE-DATA", "config": { "accountType": "spot", "baseUrlHttp": "{{Server.HttpBase}}", "baseUrlWs": "{{Server.WsBase}}", "instrumentProvider": { "loadAll": true } } }
              ],
              "executionClients": [
                { "factory": "BINANCE", "clientId": "BINANCE", "config": { "accountType": "spot", "baseUrlHttp": "{{Server.HttpBase}}", "baseUrlWs": "{{Server.WsBase}}"{{binanceExecExtra}} } },
                { "factory": "BYBIT", "clientId": "BYBIT", "config": { "productType": "linear", "baseUrlHttp": "{{Server.HttpBase}}", "baseUrlWs": "{{Server.WsBase}}" } }
              ],
              "heartbeatInterval": "00:00:00"
            }
            """;

        public RecordedRequest Single(string path) => Assert.Single(Server.RequestsTo(path));

        public ValueTask DisposeAsync() => Server.DisposeAsync();
    }

    private static string BinanceSignatureWith(string secret, RecordedRequest request)
    {
        int marker = request.RawQuery.LastIndexOf("&signature=", StringComparison.Ordinal);
        return Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(request.RawQuery[..marker])));
    }

    private static string BybitSignatureWith(string secret, string apiKey, RecordedRequest request) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(request.Header("X-BAPI-TIMESTAMP") + apiKey + request.Header("X-BAPI-RECV-WINDOW") + request.RawQuery)));

    private const string EnvFile =
        "# venue credentials for the test node\n" +
        "\n" +
        "TARDIS_API_KEY=plain-key-0001\n" +
        "export\t=ignored\n" +
        "export   \t  =ignored\n" +
        "export\tBINANCE_API_SECRET=\"double quoted secret 0002\"\n" +
        "BYBIT_API_KEY='single-quoted-key-0003'\n" +
        "   BYBIT_API_SECRET  =   spaced-secret-0004   \n" +
        "BINANCE_API_KEY=key=with=equals-0005\n" +
        "#UNUSED_API_KEY=commented-out-0006\n" +
        "this line has no assignment\n" +
        "=value-without-a-name-0007\n";

    [Fact]
    public async Task The_node_uses_credentials_parsed_from_the_env_file_by_the_documented_rules_and_never_prints_them()
    {
        using TempDirectory temp = new();
        string envFile = EnvFile.Replace("\n", "\r\n", StringComparison.Ordinal); // Windows line endings must not end up inside values

        await using NodeRun run = await RunNodeAsync(temp, v => v.NodeConfig(), envFile, globalOptions: ["--log-level", "Trace"]);
        (StubVenues venues, CliResult result) = run;

        Assert.True(result.ExitCode == 0, result.AllOutput);

        // only the first '=' separates a name from its value, and `export ` + double quotes (the secret is proven
        // through the signature it produces)
        RecordedRequest account = venues.Single("/api/v3/account");
        Assert.Equal("key=with=equals-0005", account.Header("X-MBX-APIKEY"));
        Assert.Equal(BinanceSignatureWith("double quoted secret 0002", account), account.Query("signature"));

        // single quotes, and whitespace around name and value
        RecordedRequest wallet = venues.Single("/v5/account/wallet-balance");
        Assert.Equal("single-quoted-key-0003", wallet.Header("X-BAPI-API-KEY"));
        Assert.Equal(BybitSignatureWith("spaced-secret-0004", "single-quoted-key-0003", wallet), wallet.Header("X-BAPI-SIGN"));

        // the data client of the same venue reads the same variable as its execution client
        RecordedRequest exchangeInfo = venues.Single("/api/v3/exchangeInfo");
        Assert.Equal("key=with=equals-0005", exchangeInfo.Header("X-MBX-APIKEY"));

        // five assignments; the comment, the blank line, the prose line and the nameless value do not count
        Assert.Contains("Loaded 5 variables", result.StdOut);

        // "The node logs how many variables it loaded, never their names or values."
        foreach (string secret in new[] { "plain-key-0001", "double quoted secret 0002", "single-quoted-key-0003", "spaced-secret-0004", "equals-0005", "commented-out-0006", "value-without-a-name" })
        {
            Assert.DoesNotContain(secret, result.AllOutput);
        }

        foreach (string name in new[] { "BINANCE_API_KEY", "BINANCE_API_SECRET", "BYBIT_API_KEY", "BYBIT_API_SECRET", "TARDIS_API_KEY" })
        {
            Assert.DoesNotContain(name, result.AllOutput);
        }
    }

    [Fact]
    public async Task The_node_connects_reconciles_runs_for_the_duration_and_shuts_down_cleanly()
    {
        using TempDirectory temp = new();

        await using NodeRun run = await RunNodeAsync(temp, v => v.NodeConfig(), EnvFile, configFlag: "-c");
        (StubVenues venues, CliResult result) = run;

        Assert.True(result.ExitCode == 0, result.AllOutput);
        Assert.Contains("Trading node TESTER-001 running", result.StdOut);
        Assert.Contains("Trading node TESTER-001 stopped", result.StdOut);
        Assert.Single(venues.Server.RequestsTo("/api/v3/openOrders")); // reconciliation asked Binance for open orders
        Assert.Single(venues.Server.RequestsTo("/v5/order/realtime")); // and Bybit
    }

    [Fact]
    public async Task A_rejected_signed_spot_subscription_fails_startup_without_exposing_credentials()
    {
        using TempDirectory temp = new();
        await using NodeRun run = await RunNodeAsync(temp, v => v.NodeConfig(), EnvFile, refuseStream: true);
        Assert.Equal(1, run.Result.ExitCode);
        Assert.DoesNotContain("Unhandled exception", run.Result.AllOutput, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" at Bytex.", run.Result.AllOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("Trading node TESTER-001 running", run.Result.StdOut);
        Assert.Contains("Binance refused the spot user stream", run.Result.AllOutput);
        Assert.DoesNotContain("equals-0005", run.Result.AllOutput);
        Assert.DoesNotContain("double quoted secret 0002", run.Result.AllOutput);
    }

    [Fact]
    public async Task Credentials_written_in_the_configuration_win_over_the_env_file_and_the_file_replaces_inherited_variables()
    {
        using TempDirectory temp = new();
        const string envFile = "BINANCE_API_KEY=file-key\nBINANCE_API_SECRET=file-secret\nBYBIT_API_KEY=file-bybit-key\n";
        Dictionary<string, string> inherited = new() { ["BYBIT_API_KEY"] = "inherited-bybit-key", ["BYBIT_API_SECRET"] = "inherited-bybit-secret" };

        await using NodeRun run = await RunNodeAsync(
            temp,
            v => v.NodeConfig(", \"apiKey\": \"config-key\", \"apiSecret\": \"config-secret\""),
            envFile,
            environment: inherited,
            expectedKey: "config-key",
            expectedSecret: "config-secret");
        (StubVenues venues, CliResult result) = run;

        Assert.True(result.ExitCode == 0, result.AllOutput);
        RecordedRequest account = venues.Single("/api/v3/account");
        Assert.Equal("config-key", account.Header("X-MBX-APIKEY"));
        Assert.Equal(BinanceSignatureWith("config-secret", account), account.Query("signature"));
        RecordedRequest wallet = venues.Single("/v5/account/wallet-balance");
        Assert.Equal("file-bybit-key", wallet.Header("X-BAPI-API-KEY")); // the file is the operator's explicit choice for this run
        Assert.Equal(BybitSignatureWith("inherited-bybit-secret", "file-bybit-key", wallet), wallet.Header("X-BAPI-SIGN")); // variables the file does not mention are left alone
    }

    [Fact]
    public async Task A_missing_env_file_stops_the_run_before_any_venue_is_contacted()
    {
        await using StubVenues venues = new();
        using TempDirectory temp = new();
        string config = temp.File("node.json", venues.NodeConfig());

        CliResult result = await CliRunner.RunAsync(["run", "--config", config, "--env-file", temp.Combine("does-not-exist.env"), "--duration", "00:00:01"]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("Environment file not found", result.AllOutput);
        Assert.Contains("does-not-exist.env", result.AllOutput);
        Assert.Empty(venues.Server.Requests);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"moduleHostId":"TESTER-001"}""")]
    [InlineData("""{"environment":"backtest"}""")]
    [InlineData("""{"environment":null}""")]
    [InlineData("""{"environment":"unknown"}""")]
    [InlineData("""{"environment":99}""")]
    public async Task An_invalid_runtime_is_refused_before_risk_overrides_and_node_start(string runtime)
    {
        using TempDirectory temp = new();
        string config = temp.File("invalid-runtime.json", "{\"tradingRuntime\":" + runtime + "}");
        CliResult result = await CliRunner.RunAsync(["run", "--config", config, "--max-loss", "a lot"]);
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("invalid-runtime.json", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("tradingRuntime.environment", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("sandbox or live", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled exception", result.AllOutput, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Starting trading node", result.AllOutput, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"tradingRuntime":{"environment":"sandbox"}}""")]
    [InlineData("""{"tradingRuntime":{"environment":"live"}}""")]
    public async Task Omitted_or_valid_runtime_sections_reach_the_next_preflight_check(string json)
    {
        using TempDirectory temp = new();
        // Force a later option check to refuse the command before any node is built or started.
        string config = temp.File("runtime.json", json);
        CliResult result = await CliRunner.RunAsync(["run", "--config", config, "--max-loss", "a lot"]);
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("--max-loss", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("tradingRuntime.environment", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("Starting trading node", result.AllOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_credentials_anywhere_the_run_fails_naming_the_variable_to_set()
    {
        await using StubVenues venues = new();
        using TempDirectory temp = new();
        string config = temp.File("node.json", venues.NodeConfig());

        CliResult result = await CliRunner.RunAsync(["run", "--config", config, "--duration", "00:00:01"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("BINANCE_API_KEY", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled exception", result.AllOutput, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" at Bytex.", result.AllOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_restricted_market_data_endpoint_is_reported_without_body_or_stack()
    {
        using TempDirectory temp = new();
        await using LoopbackServer venue = new(_ => StubResponse.Error(451, "untrusted venue detail"));
        string config = temp.File("node.json", $$"""
            {
              "tradingRuntime": { "moduleHostId": "TESTER-005", "environment": "sandbox" },
              "dataClients": [
                { "factory": "BINANCE", "clientId": "BINANCE-DATA", "config": { "accountType": "spot",
                  "baseUrlHttp": "{{venue.HttpBase}}", "baseUrlWs": "{{venue.WsBase}}", "instrumentProvider": { "loadAll": true } } }
              ],
              "heartbeatInterval": "00:00:00"
            }
            """);

        CliResult result = await CliRunner.RunAsync(["run", "--config", config, "--duration", "00:00:15"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("BINANCE", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("GET /api/v3/exchangeInfo returned 451", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled exception", result.AllOutput, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" at Bytex.", result.AllOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("untrusted venue detail", result.AllOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_configuration_naming_an_unknown_client_factory_fails_with_that_name()
    {
        // The factory name has to be one that will never ship. This test named KRAKEN until Kraken shipped, at
        // which point the premise inverted: the CLI stopped refusing an unknown factory and started BUILDING a real
        // Kraken client with an empty configuration, reaching the live venue for a second with no base url. So the
        // test passed or failed on whether a venue was reachable, which is the kind of test that fails in somebody
        // else's build for a reason they cannot act on.
        using TempDirectory temp = new();
        string config = temp.File("node.json", """{ "dataClients": [ { "factory": "NOTAVENUE", "clientId": "NOTAVENUE", "config": {} } ], "heartbeatInterval": "00:00:00" }""");

        CliResult result = await CliRunner.RunAsync(["run", "--config", config, "--duration", "00:00:01"]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("NOTAVENUE", result.AllOutput);
    }

    // The CLI's duration includes cold startup. Stop on observed behavior and keep the
    // duration and process timeout only as backstops if the control channel fails.
    private static async Task ObserveSandboxAsync(
        string host, Func<ControlMessage, bool> observed, params string[] options)
    {
        using TempDirectory temp = new();
        string config = temp.File("node.json", JsonSerializer.Serialize(new
        {
            tradingRuntime = new { moduleHostId = host, environment = "sandbox" },
            executionClients = new[] { new { factory = "SANDBOX", clientId = "BINANCE-SANDBOX", config = new { venue = "BINANCE", startingBalances = new[] { "1000 USDT" } } } },
            heartbeatInterval = "00:00:00",
        }));

        string channel = "ctl-" + Guid.NewGuid().ToString("N");
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(1));
        Task<CliResult> run = CliRunner.RunAsync(
            ["run", "--config", config, "--duration", "00:01:30", "--control", channel, .. options],
            timeout: TimeSpan.FromMinutes(2));
        CliResult result;
        bool confirmed = false;
        try
        {
            await using NodeControlClient client = await NodeControlClient.ConnectAsync(
                channel, TimeSpan.FromSeconds(60), deadline.Token);
            try
            {
                await client.RequestStatusAsync().WaitAsync(deadline.Token);
                await foreach (ControlMessage message in client.ReadAsync(deadline.Token))
                {
                    if (message.Type == ControlProtocol.Bye) { break; }
                    if (!confirmed && message.Type is (ControlProtocol.Status or ControlProtocol.Heartbeat) &&
                        message.Payload!.Value.GetProperty("running").GetBoolean() && observed(message))
                    {
                        await client.StopAsync().WaitAsync(deadline.Token);
                        confirmed = true;
                    }
                }
            }
            finally
            {
                if (!confirmed && !run.IsCompleted)
                {
                    await client.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
                }
            }
        }
        finally
        {
            result = await run;
        }

        Assert.True(confirmed, result.AllOutput);
        Assert.True(result.ExitCode == 0, result.AllOutput);
        Assert.Contains($"Trading node {host} running with 0 strategies", result.StdOut);
        Assert.Contains($"Trading node {host} stopped", result.StdOut);
    }

    [Fact]
    public async Task The_sandbox_factory_is_built_in_so_a_sandbox_node_runs_without_credentials_or_plugins()
    {
        await ObserveSandboxAsync("TESTER-002", _ => true);
    }

    [Fact]
    public async Task A_node_checks_itself_against_its_venues_on_the_interval_it_was_given()
    {
        // One sandbox venue reconciles once at startup. Require a second successful check.
        await ObserveSandboxAsync("TESTER-003", message =>
        {
            JsonElement checks = message.Payload!.Value.GetProperty("reconciliation");
            Assert.Equal("00:00:01", checks.GetProperty("interval").GetString());
            Assert.Equal(0, checks.GetProperty("failures").GetInt64());
            return checks.GetProperty("count").GetInt64() >= 2;
        }, "--reconcile-interval", "00:00:01");
    }

    [Fact]
    public async Task A_node_serving_a_control_channel_takes_the_heartbeat_interval_it_was_given()
    {
        // A normal status reply is not a heartbeat. Use the sender's timestamps, so
        // draining a buffered pair together cannot make the five-second default pass.
        long? previous = null;
        await ObserveSandboxAsync("TESTER-004", message =>
        {
            if (message.Type != ControlProtocol.Heartbeat) { return false; }
            long? interval = message.Ts - previous;
            previous = message.Ts;
            return interval is >= 500_000_000 and < 2_000_000_000;
        }, "--control-heartbeat", "00:00:01");
    }
}
