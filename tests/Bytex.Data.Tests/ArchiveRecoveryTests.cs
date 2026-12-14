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
    public async Task Corrupted_committed_segment_is_refused_and_reported()
    {
        MarketArchive archive = new(_temp.Root);
        await archive.WriteQuoteTicksAsync([Sample.Quote(0)]);
        ArchiveSegment segment = Assert.Single(archive.Segments("quotes", Sample.Btc.Value));
        await archive.Store.WriteTextAsync(segment.ObjectKey, "corrupt");
        await Assert.ThrowsAsync<InvalidDataException>(() => archive.QuoteTicksAsync(Sample.Btc));
        CatalogProblem problem = Assert.Single(archive.Check());
        Assert.Equal(Path.GetFileName(segment.ObjectKey), problem.File);
        Assert.Contains("integrity", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_reports_every_corrupt_or_missing_segment_by_name_and_keeps_checking_overlap()
    {
        MarketArchive archive = new(_temp.Root);
        await archive.WriteQuoteTicksAsync([Sample.Quote(1_000), Sample.Quote(2_000)]);
        await archive.WriteQuoteTicksAsync([Sample.Quote(3_000), Sample.Quote(5_000)]);
        await archive.WriteQuoteTicksAsync([Sample.Quote(4_000), Sample.Quote(6_000)]);

        IReadOnlyList<ArchiveSegment> segments = archive.Segments("quotes", Sample.Btc.Value);
        Assert.Equal(3, segments.Count);
        ArchiveSegment first = segments[0];
        ArchiveSegment second = segments[1];

        await archive.Store.WriteTextAsync(first.ObjectKey, "corrupt");
        archive.Store.Delete(second.ObjectKey);

        IReadOnlyList<CatalogProblem> problems = archive.Check();

        Assert.DoesNotContain(problems, p => p.File == "manifest");
        Assert.Contains(problems, p => p.File == Path.GetFileName(first.ObjectKey) && p.Detail.Contains("integrity", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.File == Path.GetFileName(second.ObjectKey));
        Assert.Contains(problems, p => p.Detail.Contains("overlap", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Check_reports_missing_segment_when_object_store_throws_InvalidOperationException()
    {
        LocalObjectStore inner = new(_temp.Root);
        MarketArchive writer = new(inner);
        await writer.WriteQuoteTicksAsync([Sample.Quote(1_000)]);
        await writer.WriteQuoteTicksAsync([Sample.Quote(2_000)]);

        ArchiveSegment missing = writer.Segments("quotes", Sample.Btc.Value)[0];
        inner.Delete(missing.ObjectKey);

        MarketArchive archive = new(new S3StyleMissingStore(inner));
        CatalogProblem problem = Assert.Single(archive.Check());

        Assert.Equal(Path.GetFileName(missing.ObjectKey), problem.File);
        Assert.Contains("NoSuchKey", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_reads_each_verified_segment_once()
    {
        LocalObjectStore inner = new(_temp.Root);
        await new MarketArchive(inner).WriteQuoteTicksAsync([Sample.Quote(1_000)]);
        string segmentKey = Assert.Single(new MarketArchive(inner).Segments("quotes", Sample.Btc.Value)).ObjectKey;

        CountingReadStore store = new(inner);
        Assert.Empty(new MarketArchive(store).Check());
        Assert.Equal(1, store.OpenCount(segmentKey));
    }

    [Fact]
    public async Task Concurrent_appenders_do_not_overwrite_each_others_segments_or_manifests()
    {
        LocalObjectStore store = new(_temp.Root);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => new MarketArchive(store).WriteQuoteTicksAsync([Sample.Quote(i)])));
        MarketArchive archive = new(store);
        Assert.Equal(8, (await archive.QuoteTicksAsync(Sample.Btc)).Count);
        Assert.Equal(8, archive.Segments("quotes", Sample.Btc.Value).Count);
        Assert.Empty(archive.Check());
    }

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

    private sealed class S3StyleMissingStore(IObjectStore inner) : IObjectStore
    {
        public string Location => inner.Location;
        public IReadOnlyList<StoredObject> List(string prefix) => inner.List(prefix);
        public bool Exists(string key) => inner.Exists(key);
        public void Delete(string key) => inner.Delete(key);
        public void Move(string fromKey, string toKey) => inner.Move(fromKey, toKey);
        public string ReadText(string key) => inner.ReadText(key);
        public Task WriteTextAsync(string key, string text, CancellationToken ct = default) => inner.WriteTextAsync(key, text, ct);
        public Task WriteAsync(string key, Func<Stream, Task> write, CancellationToken ct = default) => inner.WriteAsync(key, write, ct);
        public Task<Stream> OpenReadAsync(string key, CancellationToken ct = default) =>
            inner.Exists(key)
                ? inner.OpenReadAsync(key, ct)
                : Task.FromException<Stream>(new InvalidOperationException($"Object storage refused GET '{key}' with 404 NotFound (NoSuchKey)."));
    }

    private sealed class CountingReadStore(IObjectStore inner) : IObjectStore
    {
        private readonly Dictionary<string, int> _opens = new(StringComparer.Ordinal);
        public int OpenCount(string key) => _opens.TryGetValue(key, out int count) ? count : 0;
        public string Location => inner.Location;
        public IReadOnlyList<StoredObject> List(string prefix) => inner.List(prefix);
        public bool Exists(string key) => inner.Exists(key);
        public void Delete(string key) => inner.Delete(key);
        public void Move(string fromKey, string toKey) => inner.Move(fromKey, toKey);
        public string ReadText(string key) => inner.ReadText(key);
        public Task WriteTextAsync(string key, string text, CancellationToken ct = default) => inner.WriteTextAsync(key, text, ct);
        public Task WriteAsync(string key, Func<Stream, Task> write, CancellationToken ct = default) => inner.WriteAsync(key, write, ct);
        public Task<Stream> OpenReadAsync(string key, CancellationToken ct = default)
        {
            _opens[key] = OpenCount(key) + 1;
            return inner.OpenReadAsync(key, ct);
        }
    }
}
