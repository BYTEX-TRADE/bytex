using System.Text.Json;
using Bytex.Cli.Tests.Support;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Bytex.Cli.Tests;

public sealed partial class SnapshotCommandTests
{
    private const string Series = "bx-candle:v2/SIM/BTC-USDT%2FUSD/minute/1/last/provider";
    private const string Legacy = "BTC-USDT/USD.SIM-1-MINUTE-LAST-EXTERNAL";

    private static Bar Candle(int minute)
    {
        UnixNanos timestamp = new(minute * UnixNanos.NanosPerMinute);
        Price price = new(100m + minute, 2);
        return new(CandleSeries.Parse(Series), price, price, price, price, new Quantity(2m, 2),
            timestamp, timestamp.Add(TimeSpan.FromSeconds(1)));
    }

    private static async Task<(string Path, string Revision)> PinAsync(TempDirectory temp)
    {
        string source = temp.Combine("source"), snapshot = temp.Combine("snapshot");
        MarketArchive catalog = new(source);
        await catalog.WriteBarsAsync([Candle(1), Candle(2)]);
        await catalog.WriteBarsAsync([Candle(3)]);
        await catalog.WriteBarsAsync([Candle(8), Candle(9)]);
        string revision = await ArchiveSnapshot.CreateAsync(source, snapshot);
        await catalog.WriteBarsAsync([Candle(10)]);
        return (snapshot, revision);
    }

    [Fact]
    public async Task Coverage_merges_adjacent_segments_and_keeps_real_gaps_and_both_identities()
    {
        using TempDirectory temp = new();
        var (snapshot, revision) = await PinAsync(temp);
        CliResult coverage = await CliRunner.RunAsync(["catalog", "coverage", "--path", snapshot, "--revision", revision, "--legacy-keys"]);
        Assert.True(coverage.ExitCode == 0, coverage.AllOutput);
        using var ranges = JsonDocument.Parse(coverage.StdOut);
        var range = Assert.Single(ranges.RootElement.EnumerateArray());
        Assert.Equal("bars", range.GetProperty("kind").GetString());
        Assert.Equal(Legacy, range.GetProperty("key").GetString());
        Assert.Equal(Series, range.GetProperty("nativeKey").GetString());
        Assert.Equal(3, range.GetProperty("fileCount").GetInt32());
        Assert.True(range.GetProperty("sizeBytes").GetInt64() > 0);
        var spans = range.GetProperty("spans");
        Assert.Equal(2, spans.GetArrayLength());
        Assert.Equal(Candle(1).CreatedTime.ToDateTimeOffset(), range.GetProperty("start").GetDateTimeOffset());
        Assert.Equal(Candle(3).CreatedTime.ToDateTimeOffset(), spans[0].GetProperty("end").GetDateTimeOffset());
        Assert.Equal(Candle(8).CreatedTime.ToDateTimeOffset(), spans[1].GetProperty("start").GetDateTimeOffset());
        Assert.Equal(Candle(9).CreatedTime.ToDateTimeOffset(), range.GetProperty("end").GetDateTimeOffset());
    }

    [Fact]
    public async Task Bar_pages_filter_by_creation_time_and_display_event_time_in_both_directions()
    {
        using TempDirectory temp = new();
        var (snapshot, revision) = await PinAsync(temp);
        string[] options = ["catalog", "bars", "--path", snapshot, "--revision", revision, "--limit", "1"];
        CliResult forward = await CliRunner.RunAsync([.. options, "--series", Legacy, "--legacy-keys", "--start", "1970-01-01T00:02:01Z"]);
        Assert.True(forward.ExitCode == 0, forward.AllOutput);
        using var page = JsonDocument.Parse(forward.StdOut);
        var row = Assert.Single(page.RootElement.EnumerateArray());
        Assert.Equal(102m, row.GetProperty("close").GetDecimal());
        Assert.Equal(Candle(2).EventTime.ToDateTimeOffset(), row.GetProperty("at").GetDateTimeOffset());

        string output = temp.Combine("bars.json");
        CliResult last = await CliRunner.RunAsync([.. options, "--series", Series, "--end", "1970-01-01T00:09:00Z", "--output", output]);
        Assert.True(last.ExitCode == 0, last.AllOutput);
        using var tail = JsonDocument.Parse(File.ReadAllBytes(output));
        Assert.Equal(108m, Assert.Single(tail.RootElement.EnumerateArray()).GetProperty("close").GetDecimal());
    }

    [Fact]
    public async Task Summary_and_empty_period_are_bound_to_the_saved_revision()
    {
        using TempDirectory temp = new();
        var (snapshot, revision) = await PinAsync(temp);
        string[] options = ["catalog", "bars", "--path", snapshot, "--revision", revision, "--series", Series, "--summary"];
        CliResult summary = await CliRunner.RunAsync(options);
        Assert.True(summary.ExitCode == 0, summary.AllOutput);
        using var window = JsonDocument.Parse(summary.StdOut);
        Assert.Equal(5, window.RootElement.GetProperty("count").GetInt64());
        Assert.Equal(Candle(1).CreatedTime.Value, window.RootElement.GetProperty("firstCreatedTime").GetInt64());
        Assert.Equal(Candle(9).CreatedTime.Value, window.RootElement.GetProperty("lastCreatedTime").GetInt64());
        Assert.Equal(101m, window.RootElement.GetProperty("first").GetProperty("close").GetDecimal());
        Assert.Equal(109m, window.RootElement.GetProperty("last").GetProperty("close").GetDecimal());

        CliResult empty = await CliRunner.RunAsync([.. options, "--start", "1970-01-01T00:10:00Z"]);
        Assert.True(empty.ExitCode == 0, empty.AllOutput);
        using var missing = JsonDocument.Parse(empty.StdOut);
        Assert.Equal(0, missing.RootElement.GetProperty("count").GetInt64());
        Assert.Equal(JsonValueKind.Null, missing.RootElement.GetProperty("first").ValueKind);
        Assert.Equal(JsonValueKind.Null, missing.RootElement.GetProperty("last").ValueKind);
    }

    [Fact]
    public async Task Reads_reject_unpinned_catalogs_wrong_revisions_and_changed_data()
    {
        using TempDirectory temp = new();
        var (snapshot, revision) = await PinAsync(temp);
        var unpinned = await CliRunner.RunAsync(["catalog", "coverage", "--path", temp.Combine("source"), "--revision", revision]);
        Assert.NotEqual(0, unpinned.ExitCode);
        string[] args = ["catalog", "bars", "--path", snapshot, "--series", Series, "--revision"];
        var wrong = await CliRunner.RunAsync([.. args, new string('0', 64)]);
        Assert.NotEqual(0, wrong.ExitCode);

        var segment = new MarketArchive(snapshot).Segments("bars", Series)[0];
        await File.AppendAllTextAsync(Path.Combine(snapshot, segment.ObjectKey), "changed");
        var damaged = await CliRunner.RunAsync([.. args, revision]);
        Assert.NotEqual(0, damaged.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(damaged.StdOut), damaged.AllOutput);
    }

    [Theory]
    [InlineData("warnng")]
    [InlineData("99")]
    [InlineData("Debug,Warning")]
    public async Task Issue2869_Bad_log_levels_are_rejected_before_running_a_command(string value)
    {
        using TempDirectory temp = new();
        foreach (string[] args in new string[][]
        {
            ["version"],
            ["verify-keys", "--venue", "OKX", "--env-file", temp.Combine("absent")],
        })
        {
            var result = await CliRunner.RunAsync(["--log-level", value, .. args]);
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("--log-level", result.AllOutput, StringComparison.OrdinalIgnoreCase);
        }
        var good = await CliRunner.RunAsync(["--log-level", "warning", "version"]);
        Assert.True(good.ExitCode == 0, good.AllOutput);
    }

    [Fact]
    public async Task Issue2955_Catalog_summary_and_page_keep_the_last_nanosecond()
    {
        using TempDirectory temp = new();
        string source = temp.Combine("data"), path = temp.Combine("snap");
        var archive = new MarketArchive(source);
        await archive.WriteBarsAsync(Enumerable.Range(1, 3).Select(i =>
            Candle(i) with { CreatedTime = UnixNanos.FromSeconds(300).AddNanos(i) }).ToArray());
        var pin = await ArchiveSnapshot.CreateAsync(source, path);
        string[] command = ["catalog", "bars", "--path", path, "--series", Series, "--revision", pin];
        const string bound = "1970-01-01T00:05:00.000000002Z";
        var page = await CliRunner.RunAsync([.. command, "--start", bound, "--end", bound]);
        Assert.True(page.ExitCode == 0, page.AllOutput);
        using var rows = JsonDocument.Parse(page.StdOut);
        Assert.Equal(102m, Assert.Single(rows.RootElement.EnumerateArray()).GetProperty("close").GetDecimal());
        var summary = await CliRunner.RunAsync([.. command, "--start", bound, "--end", bound, "--summary"]);
        Assert.True(summary.ExitCode == 0, summary.AllOutput);
        using var report = JsonDocument.Parse(summary.StdOut);
        Assert.Equal(1, report.RootElement.GetProperty("count").GetInt32());
        Assert.Equal(300000000002L, report.RootElement.GetProperty("firstCreatedTime").GetInt64());
    }

    [Fact]
    public async Task Issue2994_Adjacent_calendar_months_have_no_gap_but_missing_April_does()
    {
        using TempDirectory temp = new();
        string source = temp.Combine("source"), target = temp.Combine("target");
        var archive = new MarketArchive(source);
        var series = CandleSeries.Parse(Series.Replace("/minute/", "/month/", StringComparison.Ordinal));
        foreach (int month in new[] { 1, 2, 3, 5, 6 })
        {
            var time = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, month, 1, 0, 0, 0, TimeSpan.Zero));
            await archive.WriteBarsAsync([Candle(month) with { CandleSeries = series, EventTime = time, CreatedTime = time }]);
        }
        string revision = await ArchiveSnapshot.CreateAsync(source, target);
        var result = await CliRunner.RunAsync(["catalog", "coverage", "--path", target, "--revision", revision]);
        Assert.True(result.ExitCode == 0, result.AllOutput);
        using var json = JsonDocument.Parse(result.StdOut);
        var spans = Assert.Single(json.RootElement.EnumerateArray()).GetProperty("spans");
        Assert.Equal(2, spans.GetArrayLength());
        Assert.Equal(3, spans[0].GetProperty("end").GetDateTimeOffset().Month);
        Assert.Equal(5, spans[1].GetProperty("start").GetDateTimeOffset().Month);
    }

    [Fact]
    public async Task Issue3144_Near_match_cannot_rewrite_another_catalog_key()
    {
        using TempDirectory temp = new();
        var source = temp.Combine("catalog");
        var archive = new MarketArchive(source);
        await archive.WriteBarsAsync([Candle(1)]);
        await archive.WriteBarsAsync([Candle(2)]);
        string wrong = Series.Replace("BTC", "btc", StringComparison.Ordinal);
        string[] cmd = ["catalog", "consolidate", "--path", source, "--kind", "bars", "--key"];
        var rejected = await CliRunner.RunAsync([.. cmd, wrong]);
        Assert.NotEqual(0, rejected.ExitCode);
        Assert.Equal(2, Assert.Single(archive.Entries()).FileCount);
        var merged = await CliRunner.RunAsync([.. cmd, Series]);
        Assert.True(merged.ExitCode == 0, merged.AllOutput);
        Assert.Equal(1, Assert.Single(new MarketArchive(source).Entries()).FileCount);
    }
}
