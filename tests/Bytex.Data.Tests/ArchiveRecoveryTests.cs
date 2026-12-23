using Bytex.Core.Model.Primitives;
using Bytex.Data.Tests.Support;

namespace Bytex.Data.Tests;

public sealed class ArchiveRecoveryTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task An_interrupted_batch_is_not_visible_and_retry_loses_no_committed_rows()
    {
        LocalObjectStore store = new(_temp.Root);
        MarketArchive archive = new(store);
        await archive.WriteQuoteTicksAsync([Sample.Quote(0)]);
        FaultStore fault = new(store) { FailCommit = true };
        await Assert.ThrowsAsync<IOException>(() => new MarketArchive(fault).WriteQuoteTicksAsync([Sample.Quote(1)]));
        Assert.Equal([Sample.Quote(0)], await new MarketArchive(store).QuoteTicksAsync(Sample.Btc));
        Assert.Equal("uncommitted", Assert.Single(archive.RecoveryObjects()).State);
        await archive.WriteQuoteTicksAsync([Sample.Quote(1)]);
        Assert.Equal([Sample.Quote(0), Sample.Quote(1)], await archive.QuoteTicksAsync(Sample.Btc));
    }

    [Fact]
    public async Task Interrupted_consolidation_keeps_originals_and_committed_retry_hides_them()
    {
        LocalObjectStore store = new(_temp.Root);
        MarketArchive archive = new(store);
        await archive.WriteQuoteTicksAsync([Sample.Quote(0)]);
        await archive.WriteQuoteTicksAsync([Sample.Quote(1)]);
        string[] original = [.. archive.Segments("quotes", Sample.Btc.Value).Select(s => s.ObjectKey)];
        await Assert.ThrowsAsync<IOException>(() => new MarketArchive(new FaultStore(store) { FailCommit = true })
            .ConsolidateAsync("quotes", Sample.Btc.Value));
        Assert.Equal(2, (await archive.QuoteTicksAsync(Sample.Btc)).Count);
        Assert.All(original, key => Assert.True(store.Exists(key)));
        Assert.Equal(2, await archive.ConsolidateAsync("quotes", Sample.Btc.Value));
        Assert.Single(archive.Segments("quotes", Sample.Btc.Value));
        Assert.All(original, key => Assert.True(store.Exists(key)));
        Assert.Equal(2, archive.RecoveryObjects().Count(o => o.State == "superseded"));
        Assert.Equal(2, (await new MarketArchive(store).QuoteTicksAsync(Sample.Btc)).Count);
    }

    [Fact]
    public async Task Negative_timestamps_and_equal_timestamp_order_survive_consolidation()
    {
        MarketArchive archive = new(_temp.Root);
        var first = Sample.Quote(0) with { CreatedTime = new UnixNanos(-10), EventTime = new UnixNanos(-11) };
        var second = Sample.Quote(0, bid: 2m) with { CreatedTime = new UnixNanos(-10), EventTime = new UnixNanos(-11) };
        await archive.WriteQuoteTicksAsync([first, second]);
        await archive.WriteQuoteTicksAsync([Sample.Quote(1)]);
        await archive.ConsolidateAsync("quotes", Sample.Btc.Value);
        Assert.Equal([first, second], await archive.QuoteTicksAsync(Sample.Btc, new UnixNanos(-10), new UnixNanos(-10)));
    }

    [Fact]
    public async Task Depth_maintenance_preserves_pinned_data_and_distinct_same_time_updates()
    {
        string source = Path.Combine(_temp.Root, "source");
        string before = Path.Combine(_temp.Root, "before");
        string after = Path.Combine(_temp.Root, "after");
        MarketArchive archive = new(source);
        var first = Sample.Depth(10, sequence: 10);
        var next = Sample.Depth(10, sequence: 11);
        await archive.WriteOrderBookDepthAsync([first, next]);
        await archive.WriteOrderBookDepthAsync([Sample.Depth(50, sequence: 12)]);
        string initial = await ArchiveSnapshot.CreateAsync(source, before);
        await archive.WriteOrderBookDepthAsync([first, next, Sample.Depth(50, sequence: 12)]);
        Assert.Equal(6, (await archive.OrderBookDepthAsync(Sample.Btc)).Count);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ArchiveSnapshot.CreateAsync(source, Path.Combine(_temp.Root, "duplicate")));
        Assert.Equal(3, await archive.ConsolidateAsync("book_depth", Sample.Btc.Value));
        Assert.Equal(3, archive.RecoveryObjects().Count(item => item.State == "superseded"));
        string current = await ArchiveSnapshot.CreateAsync(source, after);
        Assert.NotEqual(initial, current);
        var original = new MarketArchive(before);
        var compacted = new MarketArchive(after);
        Assert.Equal(initial, original.SnapshotRevision);
        Assert.Equal(current, compacted.SnapshotRevision);
        Assert.Equal(new ulong[] { 10, 11, 12 }, (await original.OrderBookDepthAsync(Sample.Btc)).Select(d => d.Sequence));
        Assert.Equal(new ulong[] { 10, 11, 12 }, (await compacted.OrderBookDepthAsync(Sample.Btc)).Select(d => d.Sequence));
        await Assert.ThrowsAsync<InvalidOperationException>(() => original.ConsolidateAsync("book_depth", Sample.Btc.Value));
        await Assert.ThrowsAsync<InvalidOperationException>(() => compacted.WriteOrderBookDepthAsync([first]));
        Assert.Equal(3, (await original.OrderBookDepthAsync(Sample.Btc)).Count);
        Assert.Equal(3, (await compacted.OrderBookDepthAsync(Sample.Btc)).Count);
    }

    [Fact]
    public async Task Corrupted_committed_segment_is_refused_and_reported()
    {
        MarketArchive archive = new(_temp.Root);
        await archive.WriteQuoteTicksAsync([Sample.Quote(0)]);
        ArchiveSegment segment = Assert.Single(archive.Segments("quotes", Sample.Btc.Value));
        await archive.Store.WriteTextAsync(segment.ObjectKey, "corrupt");
        await Assert.ThrowsAsync<InvalidDataException>(() => archive.QuoteTicksAsync(Sample.Btc));
        Assert.Contains("integrity", Assert.Single(archive.Check()).Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Concurrent_appenders_do_not_overwrite_each_others_segments_or_manifests(bool shareStore)
    {
        LocalObjectStore store = new(_temp.Root);
        var rows = Enumerable.Range(0, 8).Select(i => Sample.Quote(i)).ToArray();
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task[] writers = [.. rows.Select(async row =>
        {
            MarketArchive writer = new(shareStore ? store : new LocalObjectStore(_temp.Root));
            await start.Task;
            await writer.WriteQuoteTicksAsync([row]);
        })];
        start.SetResult();
        await Task.WhenAll(writers);

        MarketArchive reopened = new(_temp.Root);
        Assert.Equal(rows, await reopened.QuoteTicksAsync(Sample.Btc));
        Assert.Equal(rows.Length, reopened.Segments("quotes", Sample.Btc.Value).Select(s => s.ObjectKey).Distinct().Count());
        Assert.Equal(rows.Length, ManifestKeys(reopened.Store).Distinct().Count());
        Assert.Empty(reopened.RecoveryObjects());
        Assert.Empty(reopened.Check());
    }

    [Fact]
    public async Task Windows_commit_reader_allows_rename_access_but_refuses_writers_and_exclusive_handles()
    {
        if (!OperatingSystem.IsWindows()) { return; }
        MarketArchive archive = new(_temp.Root);
        await archive.WriteQuoteTicksAsync([Sample.Quote(0)]);
        string key = Assert.Single(ManifestKeys(archive.Store));
        string path = _temp.Combine(key);
        string text = File.ReadAllText(path);
        File.WriteAllText(path, text, System.Text.Encoding.UTF8); // Include a BOM.
        const FileShare shared = FileShare.ReadWrite | FileShare.Delete;

        static FileStream HoldForRename(string file) => FileSystemAclExtensions.Create(new FileInfo(file), FileMode.Open,
            System.Security.AccessControl.FileSystemRights.Read | System.Security.AccessControl.FileSystemRights.Delete,
            shared, 4096, FileOptions.None, null);

        // A Windows rename can expose the final name before its DELETE handle closes.
        // Request that access without deleting the manifest or racing the scheduler.
        using (HoldForRename(path))
        {
            Assert.Equal(text, archive.Store.ReadText(key));
            await new MarketArchive(_temp.Root).WriteQuoteTicksAsync([Sample.Quote(1)]);
        }
        string metadata = Path.GetFileName(key);
        using (HoldForRename(_temp.WriteText(metadata, text)))
        {
            Assert.Throws<IOException>(() => archive.Store.ReadText(metadata));
        }

        using (File.Open(path, FileMode.Open, FileAccess.Write, shared))
        {
            Assert.Throws<IOException>(() => archive.Segments("quotes", Sample.Btc.Value));
        }
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<IOException>(() => archive.Segments("quotes", Sample.Btc.Value));
        }

        MarketArchive reopened = new(_temp.Root);
        Assert.Equal([Sample.Quote(0), Sample.Quote(1)], await reopened.QuoteTicksAsync(Sample.Btc));
        Assert.Empty(reopened.RecoveryObjects());
    }

    [Fact]
    public async Task Staging_is_invisible_and_a_malformed_final_commit_is_refused()
    {
        MarketArchive archive = new(_temp.Root);
        await archive.WriteQuoteTicksAsync([Sample.Quote(0)]);
        string first = Assert.Single(ManifestKeys(archive.Store));
        string second = first[..(first.LastIndexOf('/') + 1)] + $"{Guid.NewGuid():N}.json";
        await archive.Store.WriteAsync(second, async stream =>
        {
            await stream.WriteAsync("{"u8.ToArray());
            Assert.Equal(first, Assert.Single(ManifestKeys(archive.Store)));
            Assert.Equal([Sample.Quote(0)], await new MarketArchive(_temp.Root).QuoteTicksAsync(Sample.Btc));
        });
        Assert.Throws<System.Text.Json.JsonException>(() => archive.Segments("quotes", Sample.Btc.Value));
    }

    [Fact]
    public void Corrupt_snapshot_receipt_with_null_or_duplicate_entries_throws_InvalidDataException()
    {
        string nullEntryDir = Path.Combine(_temp.Root, "snap-null");
        Directory.CreateDirectory(nullEntryDir);
        string nullFilesJson = "[null]";
        string nullRev = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(nullFilesJson)));
        File.WriteAllText(Path.Combine(nullEntryDir, "snapshot.json"), $$"""{"Format":1,"Revision":"{{nullRev}}","Files":{{nullFilesJson}}}""");
        Assert.Throws<InvalidDataException>(() => new MarketArchive(nullEntryDir));

        string dupDir = Path.Combine(_temp.Root, "snap-dup");
        Directory.CreateDirectory(dupDir);
        string dupFilesJson = """[{"Key":"instruments/a.json","Bytes":2,"Sha256":"44136FA355B3678A1146AD16F7E8649E94FB4FC21FE77E8310C060F61CAAFF8A"},{"Key":"instruments/a.json","Bytes":2,"Sha256":"44136FA355B3678A1146AD16F7E8649E94FB4FC21FE77E8310C060F61CAAFF8A"}]""";
        string dupRev = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(dupFilesJson)));
        File.WriteAllText(Path.Combine(dupDir, "snapshot.json"), $$"""{"Format":1,"Revision":"{{dupRev}}","Files":{{dupFilesJson}}}""");
        Assert.Throws<InvalidDataException>(() => new MarketArchive(dupDir));
    }

    [Fact]
    public async Task Snapshot_replay_store_List_validates_and_normalizes_prefixes_like_LocalObjectStore()
    {
        string source = Path.Combine(_temp.Root, "src-list");
        string snap = Path.Combine(_temp.Root, "snap-list");
        MarketArchive archive = new(source);
        await archive.WriteQuoteTicksAsync([Sample.Quote(0)]);
        await ArchiveSnapshot.CreateAsync(source, snap);

        IObjectStore replay = new MarketArchive(snap).Store;
        Assert.Throws<ArgumentNullException>(() => replay.List(null!));
        Assert.Throws<ArgumentException>(() => replay.List("../outside"));
        Assert.Equal(replay.List(string.Empty), replay.List("."));
    }

    private static IEnumerable<string> ManifestKeys(IObjectStore store) =>
        store.List("quotes").Select(o => o.Key).Where(k => k.Contains("/commits/", StringComparison.Ordinal)
            && k.EndsWith(".json", StringComparison.Ordinal));

    private sealed class FaultStore(IObjectStore inner) : IObjectStore
    {
        public bool FailCommit { get; init; }
        public string Location => inner.Location;
        public IReadOnlyList<StoredObject> List(string prefix) => inner.List(prefix);
        public bool Exists(string key) => inner.Exists(key);
        public void Delete(string key) => inner.Delete(key);
        public void Move(string fromKey, string toKey) => inner.Move(fromKey, toKey);
        public string ReadText(string key) => inner.ReadText(key);
        public Task WriteTextAsync(string key, string text, CancellationToken ct = default) => inner.WriteTextAsync(key, text, ct);
        public Task<Stream> OpenReadAsync(string key, CancellationToken ct = default) => inner.OpenReadAsync(key, ct);
        public Task WriteAsync(string key, Func<Stream, Task> write, CancellationToken ct = default) =>
            FailCommit && key.Contains("/commits/", StringComparison.Ordinal)
                ? Task.FromException(new IOException("Injected failure before manifest publication.")) : inner.WriteAsync(key, write, ct);
    }
}
