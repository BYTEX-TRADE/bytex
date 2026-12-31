using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using Floorkeeper.Tool.Data;
using Floorkeeper.Tool.Runs;

namespace Floorkeeper.Tests.Entry;

public sealed class ConfigTests
{
    /// <summary>The Engine reads the settings of a strategy only when it creates it, so reading the file proves too little.</summary>
    [Theory]
    [MemberData(nameof(EntryFiles.Paths), MemberType = typeof(EntryFiles))]
    public async Task Every_committed_config_starts_an_engine(string path)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("floorkeeper-entry-");
        try
        {
            RunFile run = RunFile.Read($"{EntryFiles.Root}/{path}");
            string archive = folder.FullName.Replace('\\', '/');
            await WriteThreeHoursAsync(run, archive);
            using EngineRun engine = new();

            BacktestResult result = await engine.RunAsync(EntryFiles.Read(path).Replace(run.Archive, archive, StringComparison.Ordinal));

            Assert.Empty(engine.Errors);
            Assert.Empty(result.FaultedStrategies);
            Assert.NotEmpty(result.Orders);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Only the tables use most of the sheets, so no config above would show that the Engine refuses a market in one.</summary>
    [Theory]
    [MemberData(nameof(EntryFiles.Sheets), MemberType = typeof(EntryFiles))]
    public void Every_market_of_a_sheet_is_one_the_engine_takes(string path)
    {
        IReadOnlyList<InstrumentRow> sheet = InstrumentSheet.Read($"{EntryFiles.Root}/{path}");

        Assert.NotEmpty(sheet);
        Assert.All(sheet, row => row.ToInstrument());
    }

    [Fact]
    public void Pairs_differ_only_in_guard_and_run_id()
    {
        Dictionary<string, string> configs = EntryFiles.Configs().ToDictionary(RunId);
        string[] unguarded = [.. configs.Keys.Where(id => id.EndsWith("-no-guard", StringComparison.Ordinal))];

        Assert.NotEmpty(unguarded);
        Assert.All(unguarded, id => Assert.Equal(
            configs[id[..^"-no-guard".Length]],
            configs[id].Replace(id, id[..^"-no-guard".Length], StringComparison.Ordinal).Replace("\"guard\": false", "\"guard\": true", StringComparison.Ordinal)));
    }

    private static string RunId(string json) => JsonNode.Parse(json)!["engine"]!["runId"]!.GetValue<string>();

    private static async Task WriteThreeHoursAsync(RunFile run, string folder)
    {
        MarketArchive archive = new(folder);
        IEnumerable<InstrumentRow> terms = InstrumentSheet.Read(run.InstrumentFile).Where(row => row.Symbol == run.Symbol);
        await archive.WriteInstrumentsAsync(terms.Select(row => row.ToInstrument()));
        Price price = new(100m, 0);
        await archive.WriteBarsAsync(
            from feed in run.Feeds
            where feed.Bars is not null
            from hour in Enumerable.Range(0, 3)
            let close = run.Start.AddNanos(hour * UnixNanos.NanosPerHour)
            select new Bar(feed.Bars!.Value, price, price, price, price, new Quantity(1_000_000m, 0), close, close));
    }
}
