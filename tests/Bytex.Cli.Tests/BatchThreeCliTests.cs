using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Cli.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Data;
using Bytex.Documents;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Cli.Tests;

public sealed partial class VerifyKeysCommandTests
{
    public sealed class BatchThreeKeyTests
    {
        [Fact]
        public async Task Issue4836_BitgetSpotDenialDoesNotDiscardIdentityOrFuturesProbes()
        {
            const string fake = $"BITGET_API_KEY={Key}\nBITGET_API_SECRET={Secret}\nBITGET_API_PASSPHRASE=fixture\n";
            var run = await VerifyAsync("BITGET", fake, req => req.Path switch
            {
                "/api/v2/spot/account/info" => StubResponse.Json("""{"code":"00000","data":{"userId":"12","authorities":["spot_trade","contract_trade"]}}"""),
                "/api/v2/spot/account/assets" => new StubResponse(403, "no access", "text/plain"),
                _ => StubResponse.Json("""{"code":"00000","data":[]}"""),
            });
            Assert.Equal(0, run.Cli.ExitCode);
            Assert.True(Fact(run.Json, "keyAccepted"));
            Assert.False(Fact(run.Json, "markets", "spot"));
            Assert.Equal(2, run.Requests.Count(r => r.Path == "/api/v2/mix/account/accounts"));
            Assert.Contains(run.Json.GetProperty("checks").EnumerateArray(), c =>
                c.GetProperty("name").GetString() == "spot" && c.GetProperty("status").GetString() == "warn");
        }

        [Theory]
        [InlineData("[]")]
        [InlineData("{\"readOnly\":\"1\",\"permissions\":{\"Spot\":[\"SpotTrade\"]}}")]
        [InlineData("{\"readOnly\":2,\"permissions\":{\"Spot\":[\"SpotTrade\"]}}")]
        public async Task Issue4950_BybitInvalidReadOnlyMetadataCannotImplyTradeAccess(string data)
        {
            var run = await VerifyAsync("BYBIT", BybitEnv, r => Bybit(r, "{\"retCode\":0,\"result\":" + data + "}"));
            AssertFailure(run, "invalid_metadata", null, null);
            Assert.Equal(JsonValueKind.Null, run.Json.GetProperty("facts").ValueKind);
            Assert.Single(run.Requests);
        }

        [Fact]
        public async Task Issue5235_BinanceMissingAccountMetadataFailsBeforePermissions()
        {
            var run = await VerifyAsync("BINANCE", BinanceEnv, _ => StubResponse.Json("[]"));
            AssertFailure(run, "invalid_metadata", null, null);
            Assert.Equal(JsonValueKind.Null, run.Json.GetProperty("facts").ValueKind);
            Assert.Single(run.Requests);
        }

        [Theory]
        [InlineData("{\"code\":-987654}", "-987654")]
        [InlineData("{}", null)]
        public async Task Issue5289_UnauthorizedKeepsUnmappedNumericCode(string body, string? code)
        {
            var run = await VerifyAsync("BINANCE", BinanceEnv, _ => StubResponse.Error(401, body));
            AssertFailure(run, "bad_key", 401, code);
        }
    }
}

public sealed partial class DocumentValidateJsonTests
{
    public sealed class BatchThreeCliTests
    {
        [Theory]
        [InlineData("2.7", true)]
        [InlineData("3.0", false)]
        public async Task Issue3811_ValidateAndNormalizeAgreeOnMinorVersion(string version, bool success)
        {
            using TempDirectory temp = new();
            var file = temp.File("strategy.json", Sound.Replace("2.0", version, StringComparison.Ordinal));
            var check = await CliRunner.RunAsync(["documents", "validate", "-d", file]);
            var normalize = await CliRunner.RunAsync(["documents", "normalize", "-d", file]);
            Assert.Equal(success, check.ExitCode == 0);
            Assert.Equal(success, normalize.ExitCode == 0);
            if (success) { Assert.Equal(version, DocumentJson.Deserialize(normalize.StdOut).SchemaVersion); }
        }

        [Fact]
        public async Task Issue4948_ExplicitIdIsCaseInsensitive()
        {
            using TempDirectory temp = new();
            var lower = temp.File("lower.json", Sound);
            var upper = temp.File("upper.json", Sound.Replace("\"id\"", "\"Id\"", StringComparison.Ordinal));
            var a = await CliRunner.RunAsync(["documents", "normalize", "-d", lower]);
            var b = await CliRunner.RunAsync(["documents", "normalize", "-d", upper]);
            Assert.Equal(0, a.ExitCode);
            Assert.Equal(0, b.ExitCode);
            Assert.Equal(a.StdOut, b.StdOut);
        }

        [Fact]
        public async Task SchemaWorkflow_CliValidationNormalizationAndConstructionShareTheContract()
        {
            using TempDirectory temp = new();
            var input = JsonNode.Parse(Sound)!;
            input["schemaVersion"] = "2.7";
            input["nodes"]![3]!["params"]!.AsObject().Remove("sizing");
            input["nodes"]!.AsArray().Add(new JsonObject { ["type"] = "risk.exit", ["id"] = "guard", ["params"] = new JsonObject() });
            input["edges"]!.AsArray().Add(new JsonObject { ["from"] = "buy:position", ["to"] = "guard:position" });
            input["candleSeriesDefinitions"]![0]!["aggregation"] = "millisecond";
            input["candleSeriesDefinitions"]![0]!["priceType"] = "mark";
            var schema = await CliRunner.RunAsync(["documents", "schema"]);
            Assert.Equal(0, schema.ExitCode);
            var props = JsonNode.Parse(schema.StdOut)!["properties"]!;
            var candle = props["candleSeriesDefinitions"]!["items"]!["properties"]!;
            Assert.Contains(candle["priceType"]!["enum"]!.AsArray(), e => e!.GetValue<string>() == "mark");
            Assert.Contains(candle["aggregation"]!["enum"]!.AsArray(), e => e!.GetValue<string>() == "millisecond");
            var file = temp.File("workflow.json", input.ToJsonString());
            var check = await CliRunner.RunAsync(["documents", "validate", "-d", file]);
            Assert.True(check.ExitCode == 0, check.AllOutput);
            var normalized = await CliRunner.RunAsync(["documents", "normalize", "-d", file]);
            Assert.True(normalized.ExitCode == 0, normalized.AllOutput);
            var doc = DocumentJson.Deserialize(normalized.StdOut);
            var strategy = new DocumentStrategy(new DocumentStrategyConfig { Document = doc });
            Assert.Equal("2.7", strategy.Document.SchemaVersion);
            var series = DocumentValidator.ToCandleSeries(doc.CandleSeriesDefinitions[0], MarketKey.Parse(doc.Instruments[0].MarketKey));
            Assert.Equal(PriceType.Mark, series.Spec.PriceType);
            Assert.Equal(SamplingMethod.Millisecond, series.Spec.Aggregation);
            input["parameters"] = JsonNode.Parse("""[{"name":"bad","type":"unknown","value":"1"}]""");
            input["nodes"]![3]!["params"]!["cancelAfterBars"] = 2147483648L;
            input["candleSeriesDefinitions"]![0]!["priceType"] = "99";
            var invalid = await CliRunner.RunAsync(["documents", "validate", "--json", "-d", temp.File("bad.json", input.ToJsonString())]);
            Assert.Equal(1, invalid.ExitCode);
            Assert.Contains("bad", invalid.StdOut);
            Assert.Contains("cancelAfterBars", invalid.StdOut);
            Assert.Contains("main", invalid.StdOut);
            Assert.Throws<InvalidOperationException>(() => new DocumentStrategy(new DocumentStrategyConfig { Document = DocumentJson.Deserialize(input.ToJsonString()) }));
        }

        private static async Task<BacktestRunConfig> Prepare(TempDirectory temp)
        {
            var archive = new MarketArchive(temp.Combine("source"));
            var btc = new CurrencyPair(new InstrumentSpec
            {
                Id = MarketKey.Parse("bx-market:v2/SIM/BTCUSDT"),
                AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
                BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USDT,
                SizeIncrement = new(0.001m, 3), PriceIncrement = new(0.01m, 2), PricePrecision = 2, SizePrecision = 3,
            });
            var series = new CandleSeries(btc.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
            await archive.WriteInstrumentsAsync([btc]);
            var price = btc.MakePrice(99);
            await archive.WriteBarsAsync(Enumerable.Range(1, 15).Select(n =>
            {
                var t = UnixNanos.FromSeconds(n * 60L);
                return new Bar(series, price, price, price, price, btc.MakeQuantity(3), t, t);
            }).ToArray());
            return new BacktestRunConfig
            {
                Engine = new BacktestEngineConfig { RunId = "batch-three" },
                Data = [new BacktestDataConfig { DataKind = "bars", CandleSeries = series, CatalogPath = temp.Combine("source") }],
                Venues = [new BacktestVenueConfig { Venue = "SIM", StartingBalances = ["1200 USDT", "1 BTC"] }],
            };
        }

        [Fact]
        public async Task Issue5293_ValidationCannotCreateMissingCatalog()
        {
            using TempDirectory temp = new();
            var doc = temp.File("strategy.json", Sound);
            var missing = temp.Combine("absent");
            var result = await CliRunner.RunAsync(["documents", "validate", "--json", "-d", doc, "--catalog", missing]);
            Assert.False(Directory.Exists(missing));
            Assert.Equal(1, result.ExitCode);
            Assert.Contains("catalog", result.StdOut, StringComparison.OrdinalIgnoreCase);
            var valid = await Prepare(temp);
            var check = await CliRunner.RunAsync(["documents", "validate", "-d", doc, "--catalog", valid.Data[0].CatalogPath]);
            Assert.True(check.ExitCode == 0, check.AllOutput);
        }

        [Fact]
        public async Task Issue5198_MigrationRejectsDirectoryAndRootBeforeStaging()
        {
            using TempDirectory temp = new();
            const string input = """
                {"schemaVersion":"1.0","name":"Example","instruments":[{"ref":"market","instrumentId":"ABC.SIM"}],
                "barTypes":[{"ref":"series","instrument":"market","aggregation":"minute","source":"external"}],
                "nodes":[{"id":"bars","type":"data.bars","params":{"barType":"series"}}]}
                """;
            var file = temp.File("legacy.json", input);
            foreach (var target in new[] { temp.Path, Path.GetPathRoot(temp.Path)! })
            {
                var run = await CliRunner.RunAsync(["migrate", "document", "--source", file, "--destination", target]);
                Assert.NotEqual(0, run.ExitCode);
                Assert.Contains("destination", run.AllOutput, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("file", run.AllOutput, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(input, File.ReadAllText(file));
                Assert.Equal(file, Assert.Single(Directory.EnumerateFileSystemEntries(temp.Path)));
            }
        }

        [Fact]
        public void Issue5201_DiagnosticsIdentifyMissingProviderAndRunDirectory()
        {
            using TempDirectory temp = new();
            var registry = new PluginRegistry();
            var request = new StrategyDefinition(DocumentStrategyProvider.ProviderId, "sample", JsonSerializer.Deserialize<JsonElement>(Sound));
            var run = new BacktestRunConfig { Data = [], Venues = [], Strategies = [request], OutputDirectory = temp.Path };
            var missing = Assert.Throws<InvalidOperationException>(() => DocumentDiagnostics.Attach(registry, [run]));
            Assert.Contains("provider", missing.Message, StringComparison.OrdinalIgnoreCase);
            registry.AddStrategyProvider(new DocumentStrategyProvider());
            var diagnostics = DocumentDiagnostics.Attach(registry, [run]);
            diagnostics.Create(request);
            var absent = Assert.Throws<InvalidOperationException>(() => diagnostics.Write("reports", default));
            Assert.Contains(temp.Combine("reports"), absent.Message);
            Directory.CreateDirectory(temp.Combine("reports"));
            diagnostics.Write("reports", default);
            Assert.True(File.Exists(Path.Combine(temp.Path, "reports", "frames.json")));
            Assert.True(File.Exists(Path.Combine(temp.Path, "reports", "decisions.jsonl")));
        }

        private static JsonNode Vault(bool batch)
        {
            var grant = new VaultArchiveGrant("", "", "", "", "", "", "", DateTimeOffset.UnixEpoch);
            var run = new BacktestRunConfig
            {
                Venues = [], Data = [],
                Strategies = [new StrategyDefinition(DocumentStrategyProvider.ProviderId, "sample", JsonSerializer.Deserialize<JsonElement>(Sound))],
            };
            return JsonSerializer.SerializeToNode(new
            {
                version = 2, grant, run = batch ? null : run,
                batch = batch ? new BacktestBatchConfig { Run = run } : null,
            }, BytexJson.Options)!;
        }

        private static async Task Refused(JsonNode json, string message)
        {
            using var request = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(json));
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => VaultHistoricalCommand.ExecuteAsync(request, default));
            Assert.Contains(message, error.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Theory]
        [InlineData("instruments")]
        [InlineData("periods")]
        [InlineData("parameterSets")]
        [InlineData("sweeps")]
        [InlineData("values")]
        [InlineData("oversized")]
        public async Task Issue5215_VaultBatchRejectsInvalidDimensionsBeforeExpansion(string dimension)
        {
            var payload = Vault(true);
            var batch = payload["batch"]!;
            if (dimension == "oversized")
            {
                batch["sweeps"] = JsonSerializer.SerializeToNode(Enumerable.Range(1, 32)
                    .Select(n => new { path = $"different.{n}", values = new[] { "1", "2" } }));
            }
            else if (dimension == "values") { batch["sweeps"] = JsonNode.Parse("""[{"path":"price","values":null}]"""); }
            else { batch[dimension] = null; }
            await Refused(payload, "batch");
        }

        [Theory]
        [InlineData("engine")]
        [InlineData("venues")]
        [InlineData("data")]
        [InlineData("runtimeModules")]
        public async Task Issue5226_VaultRequiresAllRunObjectsBeforeAccessingStorage(string name)
        {
            var payload = Vault(false);
            payload["run"]![name] = null;
            await Refused(payload, "self-contained");
        }

        [Theory]
        [InlineData("null")]
        [InlineData("[null]")]
        [InlineData("[]")]
        public async Task Issue4414_OrdinaryBacktestRequiresAtLeastOneNonNullRun(string input)
        {
            using TempDirectory temp = new();
            var bad = await CliRunner.RunAsync(["backtest", "-c", temp.File("bad.json", input)], temp.Path);
            Assert.NotEqual(0, bad.ExitCode);
            Assert.Contains("run", bad.AllOutput, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("NullReference", bad.AllOutput);
            Assert.DoesNotContain("Object reference", bad.AllOutput);
            var control = await Run(temp, await Prepare(temp));
            Assert.True(control.ExitCode == 0, control.AllOutput);
            Assert.Contains("batch-three", control.StdOut);
        }

        private static Task<CliResult> Run(TempDirectory temp, BacktestRunConfig run, params string[] args) =>
            CliRunner.RunAsync(["backtest", "-c", temp.File("case.json", JsonSerializer.Serialize(run, BytexJson.Options)), .. args], temp.Path);

        [Fact]
        public async Task Issue5230_BlankOutputCannotCreateReportsInCurrentDirectory()
        {
            using TempDirectory temp = new();
            var run = await Prepare(temp);
            foreach (var result in new[] { await Run(temp, run, "--output", ""), await Run(temp, run with { OutputDirectory = " " }) })
            {
                Assert.NotEqual(0, result.ExitCode);
                Assert.Contains("output", result.AllOutput, StringComparison.OrdinalIgnoreCase);
                Assert.False(Directory.Exists(temp.Combine("batch-three")));
            }
            var control = await Run(temp, run, "--output", temp.Combine("reports"));
            Assert.True(control.ExitCode == 0, control.AllOutput);
            Assert.NotEmpty(Directory.EnumerateFiles(temp.Combine("reports"), "*", SearchOption.AllDirectories));
        }

        [Theory]
        [InlineData("fee")]
        [InlineData("margin")]
        [InlineData("amount")]
        [InlineData("tier")]
        [InlineData("chunk")]
        [InlineData("range")]
        public async Task BacktestWorkflow_BadSettingsDoNotLeaveReports(string kind)
        {
            using TempDirectory temp = new();
            var valid = await Prepare(temp);
            var venue = valid.Venues[0];
            var stream = valid.Data[0];
            string output = temp.Combine("reports");
            var invalid = kind switch
            {
                "fee" => valid with { Venues = [venue with { FeeModel = new() }] },
                "margin" => valid with { Venues = [venue with { MarginModel = new() }] },
                "amount" => valid with { Venues = [venue with { FeeModel = new() { Kind = "fixed", Amount = " " } }] },
                "tier" => valid with { Venues = [venue with { MarginModel = new() { Kind = "rate", Tiers = [new(0, 0.1m, 0.05m)] } }] },
                "chunk" => valid with { ChunkSize = 0 },
                _ => valid with { Data = [stream with { Start = UnixNanos.FromSeconds(300), End = UnixNanos.FromSeconds(60) }] },
            };
            var json = JsonSerializer.SerializeToNode(invalid, BytexJson.Options)!;
            if (kind is "fee" or "margin") { json["venues"]![0]![kind + "Model"]!["kind"] = null; }
            var attempt = await CliRunner.RunAsync(["backtest", "-c", temp.File("bad.json", json.ToJsonString()), "-o", output], temp.Path);
            Assert.NotEqual(0, attempt.ExitCode);
            Assert.DoesNotContain("Object reference", attempt.AllOutput);
            Assert.Matches("(?i)(fee|margin|amount|tier|chunk|range|start|end)", attempt.AllOutput);
            Assert.False(Directory.Exists(output) && Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Any());
            var control = await Run(temp, valid, "-o", output);
            Assert.True(control.ExitCode == 0, control.AllOutput);
            Assert.NotEmpty(Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories));
        }
    }
}
