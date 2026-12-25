using System.Text.Json;
using Bytex.Cli.Tests.Support;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Bytex.Cli.Tests;

public sealed class SnapshotCommandTests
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
    public async Task Bar_reads_leave_out_forming_revisions()
    {
        using TempDirectory temp = new();
        string source = temp.Combine("source"), snapshot = temp.Combine("snapshot");
        MarketArchive catalog = new(source);
        // Minute 3 is still forming: the venue's update at 00:02:30 is a revision, not a closed candle.
        Price forming = new(150m, 2);
        Bar revision = new(CandleSeries.Parse(Series), forming, forming, forming, forming, new Quantity(1m, 2),
            new UnixNanos(3 * UnixNanos.NanosPerMinute), new UnixNanos(2 * UnixNanos.NanosPerMinute + 30 * UnixNanos.NanosPerSecond), IsRevision: true);
        await catalog.WriteBarsAsync([Candle(1), Candle(2), revision]);
        string revisionId = await ArchiveSnapshot.CreateAsync(source, snapshot);
        string[] options = ["catalog", "bars", "--path", snapshot, "--revision", revisionId, "--series", Series];

        CliResult summary = await CliRunner.RunAsync([.. options, "--summary"]);
        Assert.True(summary.ExitCode == 0, summary.AllOutput);
        using var window = JsonDocument.Parse(summary.StdOut);
        Assert.Equal(2, window.RootElement.GetProperty("count").GetInt64());
        Assert.Equal(102m, window.RootElement.GetProperty("last").GetProperty("close").GetDecimal());

        CliResult latest = await CliRunner.RunAsync([.. options, "--limit", "1"]);
        Assert.True(latest.ExitCode == 0, latest.AllOutput);
        using var page = JsonDocument.Parse(latest.StdOut);
        Assert.Equal(102m, Assert.Single(page.RootElement.EnumerateArray()).GetProperty("close").GetDecimal());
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
}
