using System.Text.Json.Nodes;
using Bytex.Core.Model;
using Bytex.Data.Tests.Support;
using Bytex.Persistence.S3;

namespace Bytex.Data.Tests;

[Collection("environment")]
public sealed class BatchThreeStorageTests
{
    [Fact]
    public async Task Issue3601_PreCancelled_read_does_not_open_a_handle()
    {
        using TempDirectory dir = new();
        var store = new LocalObjectStore(dir.Root);
        await store.WriteTextAsync("seed.txt", "complete");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await using var unexpected = await store.OpenReadAsync("seed.txt", new CancellationToken(true));
        });
        store.Move("seed.txt", "final.txt");
        Assert.Equal("complete", store.ReadText("final.txt"));
    }

    [Fact]
    public async Task Issue4733_An_inverted_interval_never_reads_the_enclosing_segment()
    {
        var store = new MemoryObjectStore();
        MarketArchive archive = new(store);
        await archive.WriteQuoteTicksAsync([Sample.Quote(1), Sample.Quote(7)]);
        string key = Assert.Single(archive.Segments("quotes", Sample.Btc.Value)).ObjectKey;
        await store.WriteTextAsync(key, "would fail integrity verification");
        Assert.Empty(await archive.QuoteTicksAsync(Sample.Btc, Sample.At(5), Sample.At(3)));
        await Assert.ThrowsAsync<InvalidDataException>(() => archive.QuoteTicksAsync(Sample.Btc, Sample.At(3), Sample.At(5)));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("  placeholder  ", "placeholder")]
    public void Issue4888_Session_setting_is_optional_and_trimmed(string? setting, string? expected)
    {
        string[] names = [S3Credentials.EnvAccessKey, S3Credentials.EnvSecretKey, S3Credentials.EnvSessionToken];
        var saved = names.Select(Environment.GetEnvironmentVariable).ToArray();
        try
        {
            Environment.SetEnvironmentVariable(names[0], "fixture");
            Environment.SetEnvironmentVariable(names[1], "fixture");
            Environment.SetEnvironmentVariable(names[2], setting);
            Assert.Equal(expected, S3Credentials.FromEnvironment().SessionToken);
        }
        finally
        {
            for (int i = 0; i < names.Length; i++) { Environment.SetEnvironmentVariable(names[i], saved[i]); }
        }
    }

    private static S3ObjectStoreConfig Limits => new()
    {
        Bucket = "offline", Endpoint = "http://127.0.0.1:1", PageSize = 1, SpoolThresholdBytes = 0, MaxObjectBytes = 1,
    };

    [Theory]
    [InlineData("spool")]
    [InlineData("size")]
    [InlineData("page")]
    public async Task Issue4890_Object_limits_are_validated_at_construction(string field)
    {
        var wire = S3RequestTests.RecordResponse(field == "page"
            ? "<ListBucketResult><Contents><Key>item</Key><Size>1</Size></Contents></ListBucketResult>"
            : "x");
        using var client = wire.Client;
        S3Credentials credentials = new("fixture", "fixture");
        var invalid = field switch
        {
            "spool" => Limits with { SpoolThresholdBytes = -1 },
            "size" => Limits with { MaxObjectBytes = 0 },
            _ => Limits with { PageSize = 0 },
        };
        Assert.Throws<ArgumentOutOfRangeException>(() => { using var unexpected = new S3ObjectStore(invalid, credentials, client); });
        Assert.Empty(wire.Requests);

        using var valid = new S3ObjectStore(Limits, credentials, client);
        if (field == "spool")
        {
            await using var stream = await valid.OpenReadAsync("item");
            Assert.IsType<FileStream>(stream);
            Assert.True(stream.CanSeek);
            Assert.Equal(0, stream.Position);
            Assert.Equal((int)'x', stream.ReadByte());
        }
        else if (field == "size")
        {
            await valid.WriteTextAsync("item", "x");
            await Assert.ThrowsAsync<InvalidOperationException>(() => valid.WriteTextAsync("larger", "xx"));
            Assert.Equal(HttpMethod.Put, Assert.Single(wire.Requests).Method);
            Assert.Equal("x"u8.ToArray(), Assert.Single(wire.Bodies));
        }
        else
        {
            Assert.Equal("item", Assert.Single(valid.List("")).Key);
            var query = Assert.Single(wire.Requests).RequestUri!.Query;
            Assert.Contains("max-keys=1", query.TrimStart('?').Split('&'));
        }
    }

    [Fact]
    public async Task Issue4894_PreCancelled_write_skips_the_producer()
    {
        using var store = new S3ObjectStore(Limits, new S3Credentials("fixture", "fixture"));
        int writes = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.WriteAsync("object", _ => { writes++; return Task.CompletedTask; }, new CancellationToken(true)));
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData('"', "iso")]
    [InlineData('\r', "iso")]
    [InlineData('\n', "iso")]
    [InlineData(',', "  ")]
    public void Issue4900_Invalid_CSV_dialect_is_rejected_even_without_rows(char separator, string format)
    {
        using TempDirectory dir = new();
        string empty = dir.WriteText("empty.csv", "");
        var market = TestInstruments.BtcUsdt();
        CsvColumns invalid = new() { Separator = separator, TimestampFormat = format };
        Assert.ThrowsAny<ArgumentException>(() => CsvLoader.LoadBars(empty, market, Sample.BtcMinute, invalid));
        Assert.ThrowsAny<ArgumentException>(() => CsvLoader.LoadTradeTicks(empty, market, invalid));
        Assert.ThrowsAny<ArgumentException>(() => CsvLoader.LoadQuoteTicks(empty, market, invalid));
        string valid = dir.WriteLines("good.csv", "timestamp;open;high;low;close;volume", "1700000000;2;3;1;2;1");
        Assert.Equal(2m, Assert.Single(CsvLoader.LoadBars(valid, market, Sample.BtcMinute,
            new CsvColumns { Separator = ';', TimestampFormat = "unix_s" })).Close.Value);
    }

    [Theory]
    [InlineData("\"Format\":1,")]
    [InlineData("\"Shadow\":true,")]
    public async Task Issue4903_A_snapshot_receipt_must_be_unambiguous(string extra)
    {
        using TempDirectory dir = new();
        string origin = dir.Combine("origin"), copy = dir.Combine("copy");
        await new MarketArchive(origin).WriteBarsAsync([Sample.Bar(1)]);
        string revision = await ArchiveSnapshot.CreateAsync(origin, copy);
        var snapshot = new MarketArchive(copy);
        Assert.Equal(revision, snapshot.SnapshotRevision);
        Assert.Single(await snapshot.BarsAsync(Sample.BtcMinute));
        string path = Path.Combine(copy, "snapshot.json");
        var raw = await File.ReadAllTextAsync(path);
        await File.WriteAllTextAsync(path, raw.Insert(1, extra));
        Assert.Throws<InvalidDataException>(() => new MarketArchive(copy));
    }

    [Fact]
    public void Issue4990_A_padded_store_URI_cannot_be_a_local_directory()
    {
        S3Location.Register();
        const string address = "  s3://offline/bars  ";
        Assert.Equal("s3", ObjectStores.SchemeOf(address));
        using var store = Assert.IsType<S3ObjectStore>(ObjectStores.Open(address));
        Assert.Contains("offline/bars", store.Location, StringComparison.Ordinal);
    }

    [Fact]
    public void Issue5107_Request_paths_start_at_the_root()
    {
        Assert.Equal("/", SigV4.EncodePath(""));
        Assert.Equal("/one/a%20b", SigV4.EncodePath("/one/a b"));
        Assert.Equal("/one/a%20b", SigV4.EncodePath("one/a b"));
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://storage.invalid/one/a");
        Assert.Throws<ArgumentException>(() => SigV4.Sign(request, "one/a", SigV4.EmptyPayloadHash,
            new S3Credentials("fixture", "fixture"), "local", DateTimeOffset.UnixEpoch));
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("duplicate")]
    public async Task Issue5130_Manifest_records_are_checked_before_enumeration(string field)
    {
        MemoryObjectStore store = new();
        await new MarketArchive(store).WriteQuoteTicksAsync([Sample.Quote(2)]);
        string key = Assert.Single(store.List("quotes"), f => f.Key.Contains("/commits/", StringComparison.Ordinal)).Key;
        string prefix = key[..key.IndexOf("/commits/", StringComparison.Ordinal)];
        ArchiveJournal journal = new(store);
        var commit = Assert.Single(journal.Commits(prefix)).Commit;
        Assert.Null(commit.SourceHash);
        var node = JsonNode.Parse(store.ReadText(key))!.AsObject();
        node.Remove("SourceHash");
        await store.WriteTextAsync(key, node.ToJsonString());
        Assert.Single(journal.Commits(prefix));
        if (field == "hash") { node["SourceHash"] = new string('z', 64); }
        else
        {
            var copy = node["Segments"]![0]!.DeepClone();
            copy["Ordinal"] = 1;
            node["Segments"]!.AsArray().Add(copy);
        }
        await store.WriteTextAsync(key, node.ToJsonString());
        Assert.Throws<InvalidDataException>(() => journal.Commits(prefix));
    }

    private sealed class EmptyLocation(string location) : IObjectStore
    {
        internal int Calls { get; private set; }
        public string Location => location;
        public IReadOnlyList<StoredObject> List(string prefix) { Calls++; return []; }
        public bool Exists(string key) => throw new InvalidOperationException();
        public void Delete(string key) => throw new InvalidOperationException();
        public void Move(string fromKey, string toKey) => throw new InvalidOperationException();
        public string ReadText(string key) => throw new InvalidOperationException();
        public Task WriteTextAsync(string key, string text, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<Stream> OpenReadAsync(string key, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task WriteAsync(string key, Func<Stream, Task> write, CancellationToken ct = default) => throw new InvalidOperationException();
    }

    [Theory]
    [InlineData("s3://bucket/Feed")]
    [InlineData("s3://bucket/Feed/new")]
    public async Task Issue5240_Only_scheme_casing_differs_between_overlapping_stores(string location)
    {
        EmptyLocation source = new("S3://bucket/Feed"), target = new(location);
        await Assert.ThrowsAsync<ArgumentException>(() => LegacyArchiveMigration.ConvertAsync(source, target));
        Assert.Equal((0, 0), (source.Calls, target.Calls));
    }

    [Fact]
    public async Task Issue5243_Missing_source_does_not_create_destination_parent()
    {
        using TempDirectory dir = new();
        LocalObjectStore store = new(dir.Root);
        Assert.ThrowsAny<IOException>(() => store.Move("absent", "new/target"));
        Assert.False(Directory.Exists(dir.Combine("new")));
        await store.WriteTextAsync("exists", "original");
        store.Move("exists", "new/target");
        Assert.Equal("original", store.ReadText("new/target"));
    }

    [Fact]
    public void Issue5252_Only_a_seconds_fraction_accepts_the_decimal_comma()
    {
        Assert.Equal(123456789L, CsvLoader.ParseTimestamp("1970-01-01T00:00:00,123456789Z", "iso").Value);
        Assert.Throws<FormatException>(() => CsvLoader.ParseTimestamp("2024,01,02T10:00:00Z", "iso"));
        Assert.Throws<ArgumentNullException>(() => CsvLoader.ParseTimestamp(null!, "iso"));
    }
}

public sealed partial class S3RequestTests
{
    internal static (HttpClient Client, List<HttpRequestMessage> Requests, List<byte[]> Bodies) RecordResponse(string response)
    {
        Recorder recorder = new() { Response = response };
        return (new HttpClient(recorder), recorder.Requests, recorder.Bodies);
    }
}
