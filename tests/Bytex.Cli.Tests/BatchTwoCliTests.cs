using System.Reflection;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Cli.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using Bytex.Documents.Validation;

namespace Bytex.Cli.Tests;

public sealed class BatchTwoCliTests
{
    [Fact]
    public void Issue4261_MissingFitnessCannotPrintAsTheMaximumOnMinimization()
    {
        BacktestSearchObjective objective = new() { Minimize = true, Figure = "returnPercent", Currency = "USDT" };
        Assert.Null(Program.ReportedFigure(objective, decimal.MinValue));
        Assert.Null(Program.ReportedFigure(objective, null));
        Assert.Equal(-4.75m, Program.ReportedFigure(objective, 4.75m));
    }

    [Fact]
    public void Issue4289_WarmupRangesUseTheExactMarketSpelling()
    {
        using TempDirectory temp = new();
        var upper = CandleSeries.Parse("bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider");
        var lower = CandleSeries.Parse("bx-candle:v2/SIM/btcusdt/minute/1/last/provider");
        var type = typeof(DocumentCommands).GetNestedType("CatalogValidationContext", BindingFlags.NonPublic)!;
        var context = (IValidationContext)Activator.CreateInstance(type, new MarketArchive(temp.Combine("case")), TradingEnvironment.Backtest)!;
        // A logical catalog may expose case-distinct keys even when the local filesystem cannot.
        var entries = new Lazy<IReadOnlyList<CatalogEntry>>(() =>
        [
            new CatalogEntry("bars", upper.ToString(), 1, UnixNanos.FromSeconds(60), UnixNanos.FromSeconds(6000), 1024),
            new CatalogEntry("bars", lower.ToString(), 1, UnixNanos.FromSeconds(60), UnixNanos.FromSeconds(120), 64),
        ]);
        type.GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(context, entries);
        Assert.Equal(UnixNanos.FromSeconds(6000), context.DataRange(upper)!.Value.End);
        Assert.Equal(UnixNanos.FromSeconds(120), context.DataRange(lower)!.Value.End);
    }
}

public sealed partial class DocumentValidateJsonTests
{
    public sealed class BatchTwoDocumentInputTests
    {
        [Theory]
        [InlineData("name")]
        [InlineData("Name")]
        public async Task Issue5213_ValidationAndNormalizationRejectAmbiguousInput(string name)
        {
            using TempDirectory temp = new();
            string duplicate = Sound.Insert(Sound.IndexOf('{') + 1, "\"" + name + "\":\"superseded\",");
            string bad = temp.File("duplicate.json", duplicate);
            string valid = temp.File("original.json", Sound);
            foreach (string command in new[] { "validate", "normalize" })
            {
                var control = await CliRunner.RunAsync(["documents", command, "-d", valid]);
                Assert.True(control.ExitCode == 0, control.AllOutput);
                var result = await CliRunner.RunAsync(["documents", command, "-d", bad]);
                Assert.NotEqual(0, result.ExitCode);
                Assert.Contains("duplicate", result.AllOutput, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}

public sealed partial class SnapshotCommandTests
{
    public sealed class BatchTwoSnapshotTests
    {
        [Fact]
        public async Task Issue5363_ListingAndSummaryAgreeOnTheLastClosedCandle()
        {
            using TempDirectory temp = new();
            string source = temp.Combine("candles"), snapshot = temp.Combine("published");
            MarketArchive catalog = new(source);
            await catalog.WriteBarsAsync([Candle(1), Candle(2) with { IsRevision = true }]);
            var revision = await ArchiveSnapshot.CreateAsync(source, snapshot);
            string[] options = ["catalog", "bars", "--path", snapshot, "--revision", revision, "--series", Series];
            var page = await CliRunner.RunAsync(options);
            var statistics = await CliRunner.RunAsync([.. options, "--summary"]);
            Assert.True(page.ExitCode == 0, page.AllOutput);
            Assert.True(statistics.ExitCode == 0, statistics.AllOutput);
            using JsonDocument listing = JsonDocument.Parse(page.StdOut);
            using JsonDocument summary = JsonDocument.Parse(statistics.StdOut);
            Assert.Equal(101m, Assert.Single(listing.RootElement.EnumerateArray()).GetProperty("close").GetDecimal());
            Assert.Equal(1, summary.RootElement.GetProperty("count").GetInt32());
            Assert.Equal(101m, summary.RootElement.GetProperty("last").GetProperty("close").GetDecimal());
        }
    }
}
