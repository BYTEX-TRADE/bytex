using System.Text.Json;
using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Plugins;
using Bytex.Data;

namespace Bytex.Backtest.Tests;

public sealed class BatchThreePlans : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("bytex-simulation-");
    private readonly Instrument _spot = TestInstruments.Spot();
    private static readonly MarginTierConfig Tier = new(0, 0.20m, 0.10m);
    private static readonly BacktestVenueConfig Venue = new() { Venue = "SIM", StartingBalances = ["1200 USDT"] };
    private static readonly JsonElement Settings = JsonSerializer.SerializeToElement(new { limits = new { step = 1 } });
    private static readonly BacktestRunConfig Plan = new()
    {
        Venues = [Venue],
        Data = [],
        Strategies = [new StrategyDefinition("synthetic", "strategy", Settings)],
    };

    private static BacktestBatchConfig Sweep(params string[] values) => new()
    {
        Run = Plan,
        Sweeps = [new BacktestSweep { Path = "limits.step", Values = values }],
    };

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void Issue4428_SearchRefusesInvalidMetadataBeforeSampling()
    {
        var choice = new BacktestSearchParameter { Path = "limits.step", Choices = ["1", "3"] };
        var valid = new BacktestSearchConfig { Run = Plan, Space = [choice] };
        BacktestSearchPlanner.Validate(valid);
        BacktestSearchPlanner.Validate(valid with { Space = [new() { Path = choice.Path, Min = 1, Max = 2 }] });
        Assert.Throws<InvalidOperationException>(() => BacktestSearchPlanner.Validate(valid with { MaxParallel = 0 }));
        foreach (var invalid in new[] { choice with { Path = " " }, choice with { Strategy = -1 },
                     choice with { Min = 1 }, choice with { Max = 4 } })
        {
            Assert.Throws<InvalidOperationException>(() => BacktestSearchPlanner.Validate(valid with { Space = [invalid] }));
        }
    }

    [Fact]
    public void Issue4778_ParameterPathsDoNotAcceptBlankSegments()
    {
        foreach (var path in new[] { ".step", "limits..step", "limits. .step", "limits." })
        {
            Assert.Throws<ArgumentException>(() => BacktestBatchPlanner.SetValue(Settings, path, "7"));
            Assert.Throws<ArgumentException>(() => BacktestBatchPlanner.GetText(Settings, path));
        }

        Assert.Equal("1", BacktestBatchPlanner.GetText(Settings, "limits.step"));
        var changed = BacktestBatchPlanner.SetValue(Settings, "limits.step", "7");
        Assert.Equal("7", BacktestBatchPlanner.GetText(changed, "limits.step"));
        Assert.Single(changed.GetProperty("limits").EnumerateObject());
    }

    [Fact]
    public void Issue4780_ExpansionPreservesOnlyOrderedPeriods()
    {
        var start = Scripted.Ms(100);
        var end = Scripted.Ms(300);
        var batch = Sweep("1") with { Periods = [new BacktestPeriod(start, end)] };
        var run = Assert.Single(BacktestBatchPlanner.Expand(batch)).Run;
        Assert.Equal(start, run.Start);
        Assert.Equal(end, run.End);
        Assert.Throws<InvalidOperationException>(() =>
            BacktestBatchPlanner.Expand(batch with { Periods = [new BacktestPeriod(end, start)] }));
    }

    [Fact]
    public async Task Issue5065_NullOverridesOrIncompleteBatchesStopBeforeExpansion()
    {
        Assert.Throws<ArgumentNullException>(() => BacktestBatchPlanner.SetValue(Settings, "limits.step", null!));
        var node = new BacktestNode();
        string output = Path.Combine(_root.FullName, "batch");
        var run = Plan with { OutputDirectory = output };
        var batch = Sweep("10") with { Run = run };
        foreach (var invalid in new[]
        {
            batch with { Run = null! }, batch with { Sweeps = null! }, batch with { Sweeps = [null!] },
            batch with { Sweeps = [new() { Path = "limits.step", Values = null! }] },
            batch with { Run = Plan with { Data = null! } }, Sweep("4", null!),
            batch with { Run = run with { Strategies = [null!] } },
            batch with { Run = run with { Strategies = [.. run.Strategies, null!] } },
            batch with { Run = run with { Data = [null!] } },
            batch with { Run = run with { Venues = [null!] } },
            batch with { Run = run with { RuntimeModules = [null!] } },
        })
        {
            var planning = Assert.Throws<InvalidOperationException>(() => BacktestBatchPlanner.Expand(invalid));
            var execution = await Assert.ThrowsAsync<InvalidOperationException>(() => node.RunBatchAsync(invalid));
            Assert.Equal(planning.Message, execution.Message);
        }

        Assert.False(Directory.Exists(output));
        Assert.Equal(1, Settings.GetProperty("limits").GetProperty("step").GetInt32());
        Assert.Single(BacktestBatchPlanner.Expand(batch));
    }

    [Fact]
    public void Issue5875_ScientificSweepValuesBecomeNumbers()
    {
        var runs = BacktestBatchPlanner.Expand(Sweep("2.5e-3", "0.0025"));
        Assert.Equal(2, runs.Count);
        Assert.All(runs, row =>
        {
            var step = row.Run.Strategies[0].Payload.GetProperty("limits").GetProperty("step");
            Assert.Equal(JsonValueKind.Number, step.ValueKind);
            Assert.Equal(0.0025m, step.GetDecimal());
        });
    }

    [Fact]
    public async Task Issue4795_NullModelKindsAndMissingAmountsProduceConfigErrors()
    {
        var fee = new FeeModelConfig { Kind = null! };
        var margin = new MarginModelConfig { Kind = null! };
        var feeError = Assert.Throws<InvalidOperationException>(() => fee.Build());
        var marginError = Assert.Throws<ArgumentException>(() => margin.Build());
        Assert.Throws<InvalidOperationException>(() => new FeeModelConfig { Kind = "fixed", Amount = " " }.Build());
        Assert.Throws<InvalidOperationException>(() => new FeeModelConfig { Kind = "perContract", Amount = "\t" }.Build());
        Assert.Throws<InvalidOperationException>(() =>
            new FeeModelConfig { Kind = "perContract", Amount = "1 USDT", MakerAmount = " " }.Build());
        Assert.IsType<FixedFeeModel>(new FeeModelConfig { Kind = "fixed", Amount = "1 USDT" }.Build());

        var source = await LocalRun();
        var snapshot = Path.Combine(_root.FullName, "pinned");
        var revision = await ArchiveSnapshot.CreateAsync(source.Data[0].CatalogPath, snapshot);
        var run = source with { Data = [source.Data[0] with { CatalogPath = snapshot, CatalogRevision = revision }] };
        var node = new BacktestNode();
        var historicalFee = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            node.RunHistoricalAsync(run with { Venues = [Venue with { FeeModel = fee }] }));
        var historicalMargin = await Assert.ThrowsAsync<ArgumentException>(() =>
            node.RunHistoricalAsync(run with { Venues = [Venue with { MarginModel = margin }] }));
        Assert.Equal(feeError.Message, historicalFee.Message);
        Assert.Equal(marginError.Message, historicalMargin.Message);
    }

    [Fact]
    public void Issue5163_ExplicitMarginTiersCannotBeIgnored()
    {
        var model = new MarginModelConfig { Kind = "rate", Tiers = [Tier] };
        Assert.Throws<ArgumentException>(() => model.Build());
        var tiers = Assert.IsType<TieredMarginModel>((model with { Kind = "tiered" }).Build());
        Assert.Equal(Tier.Initial, Assert.Single(tiers.Tiers).InitialRate);
        Assert.IsType<RateMarginModel>(new MarginModelConfig().Build());
    }

    [Fact]
    public void Issue5051_FingerprintComparesAggregateBalancesAndCaseInsensitiveNames()
    {
        string Hash(BacktestVenueConfig config) => HistoricalConfiguration.Hash(
            Plan with { Venues = [config] }, new Dictionary<MarketKey, Instrument>());
        var config = Venue with
        {
            StartingBalances = ["200 USDT", "1 BTC"],
            FeeModel = new FeeModelConfig { Kind = "percent", Rate = 0.001m },
            MarginModel = new MarginModelConfig { Kind = "rate" },
            Modules = [new() { Name = "rolloverInterest", Parameters = new Dictionary<string, string>
            {
                ["rolloverTimeOfDay"] = "04:00:00", ["longDailyRate"] = "0.001", ["shortDailyRate"] = "0.002",
            } }],
        };
        var expected = Hash(config);
        Assert.Contains("fee model", Assert.Throws<InvalidOperationException>(() =>
            Hash(config with { FeeModel = config.FeeModel with { Kind = null! } })).Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(nameof(MarginModelConfig.Kind), Assert.Throws<ArgumentException>(() =>
            Hash(config with { MarginModel = config.MarginModel with { Kind = null! } })).ParamName);
        Assert.Equal(expected, Hash(config with { StartingBalances = ["1 BTC", "20 USDT", "180 USDT"] }));
        Assert.Equal(expected, Hash(config with
        {
            FeeModel = config.FeeModel with { Kind = "PERCENT" },
            MarginModel = config.MarginModel with { Kind = "RATE" },
            Modules = [config.Modules[0] with { Name = "ROLLOVERINTEREST" }],
        }));
        var fees = config with { FeeModel = null, Fees = new FeeSettings { Mode = "venue" } };
        Assert.Equal(Hash(fees), Hash(fees with { Fees = new FeeSettings { Mode = "VENUE" } }));
        Assert.NotEqual(expected, Hash(config with { StartingBalances = ["201 USDT", "1 BTC"] }));
        Assert.NotEqual(expected, Hash(config with { FeeModel = config.FeeModel with { Rate = 0.002m } }));
    }

    private async Task<BacktestRunConfig> LocalRun()
    {
        var archive = new MarketArchive(Path.Combine(_root.FullName, "source"));
        await archive.WriteInstrumentsAsync([_spot]);
        await archive.WriteQuoteTicksAsync([Scripted.Quote(_spot, 200, 80, 81)]);
        return new BacktestRunConfig
        {
            Data = [new() { CatalogPath = archive.RootPath, DataKind = "quotes", MarketKey = _spot.Id }],
            Venues = [Venue],
        };
    }

    [Fact]
    public async Task Issue5167_DirectBuildRejectsBadChunksAndStreamBoundsBeforeLoading()
    {
        var source = await LocalRun();
        var snapshot = Path.Combine(_root.FullName, "pinned");
        var revision = await ArchiveSnapshot.CreateAsync(source.Data[0].CatalogPath, snapshot);
        var run = source with { Data = [source.Data[0] with { CatalogPath = snapshot, CatalogRevision = revision }] };
        var node = new BacktestNode();
        var chunk = run with { ChunkSize = 0 };
        var inverted = run with { Data = [run.Data[0] with { Start = Scripted.Ms(300), End = Scripted.Ms(100) }] };
        await Assert.ThrowsAsync<ArgumentException>(() => node.RunHistoricalAsync(chunk));
        await Assert.ThrowsAsync<InvalidOperationException>(() => node.RunHistoricalAsync(inverted));
        async Task<Exception?> BuildFailure(BacktestRunConfig config) =>
            await Record.ExceptionAsync(async () => { using var candidate = await node.BuildEngineAsync(config); });

        var chunkFailure = await BuildFailure(chunk);
        var streamFailure = await BuildFailure(inverted);
        Assert.IsType<ArgumentException>(chunkFailure);
        Assert.IsType<ArgumentException>(streamFailure);
        using var engine = await node.BuildEngineAsync(run);
        Assert.Single(engine.Data);
    }

    [Fact]
    public async Task BatchThreeReportWorkflow_InvalidRunsLeaveNoReportsAndValidRunWritesToRequestedLocation()
    {
        var node = new BacktestNode();
        var root = Path.Combine(_root.FullName, "reports");
        var run = (await LocalRun()) with { OutputDirectory = root };
        var fee = Venue with { FeeModel = new FeeModelConfig { Kind = "fixed", Amount = " " } };
        var margin = Venue with { MarginModel = new MarginModelConfig { Tiers = [Tier] } };
        await Assert.ThrowsAsync<InvalidOperationException>(() => node.RunAsync(run with { Venues = [fee] }));
        await Assert.ThrowsAsync<ArgumentException>(() => node.RunAsync(run with { Venues = [margin] }));
        await Assert.ThrowsAsync<ArgumentException>(() => node.RunAsync(run with { ChunkSize = -1 }));
        Assert.False(Directory.Exists(root));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => node.RunAsync(run with { OutputDirectory = "" }));
        Assert.False(Directory.Exists(Path.Combine(Environment.CurrentDirectory, run.Engine.RunId)));
        var result = await node.RunAsync(run);
        Assert.Equal(1, result.Iterations);
        Assert.True(File.Exists(Path.Combine(root, result.RunId, "result.json")));
    }
}
