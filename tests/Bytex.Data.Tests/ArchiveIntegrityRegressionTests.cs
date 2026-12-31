using Bytex.Data.Tests.Support;

namespace Bytex.Data.Tests;

public sealed partial class S3RequestTests
{
    [Fact]
    public void Issue3202_List_ignores_only_empty_folder_markers()
    {
        var (store, wire) = Store("catalog");
        using (store)
        {
            wire.Response = "<ListBucketResult><Contents><Key>catalog/</Key><Size>0</Size></Contents>"
                + "<Contents><Key>catalog/sub/</Key><Size>0</Size></Contents>"
                + "<Contents><Key>catalog/empty.txt</Key><Size>0</Size></Contents></ListBucketResult>";
            Assert.Equal("empty.txt", Assert.Single(store.List("")).Key);
            wire.Response = "<ListBucketResult><Contents><Key>catalog/sub/</Key><Size>1</Size></Contents></ListBucketResult>";
            Assert.Throws<InvalidDataException>(() => store.List(""));
        }
    }

    [Fact]
    public async Task Issue3202_Migration_can_rescan_an_empty_prefix_with_directory_markers()
    {
        var (store, wire) = Store("catalog");
        using (store)
        using (TempDirectory temp = new())
        {
            wire.Response = "<ListBucketResult><Contents><Key>catalog/</Key><Size>0</Size></Contents></ListBucketResult>";
            var target = new LocalObjectStore(temp.Root);
            await LegacyArchiveMigration.ConvertAsync(store, target);
            Assert.True(target.Exists("migration/completed.json"));
            Assert.True(wire.Requests.Count >= 2);
            Assert.All(wire.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
        }
    }
}

public sealed class ArchiveIntegrityRegressionTests
{
    [Fact]
    public async Task Issue2988_Store_reuse_preserves_pin_and_filters_uncommitted_files()
    {
        using TempDirectory temp = new();
        string source = Path.Combine(temp.Root, "source");
        string target = Path.Combine(temp.Root, "target");
        await new MarketArchive(source).WriteQuoteTicksAsync([Sample.Quote(1)]);
        string pin = await ArchiveSnapshot.CreateAsync(source, target);
        var original = new MarketArchive(target);
        await File.WriteAllTextAsync(Path.Combine(target, "unexpected.txt"), "extra");
        var reopened = new MarketArchive(original.Store);
        Assert.Equal(pin, reopened.SnapshotRevision);
        Assert.False(reopened.Store.Exists("unexpected.txt"));
        Assert.Single(await reopened.QuoteTicksAsync(Sample.Btc));
    }

    [Fact]
    public async Task Issue2895_Immutable_manifest_can_be_copied_with_an_outstanding_delete_handle()
    {
        using TempDirectory temp = new();
        string source = Path.Combine(temp.Root, "source");
        string target = Path.Combine(temp.Root, "target");
        var archive = new MarketArchive(source);
        await archive.WriteQuoteTicksAsync([Sample.Quote(1)]);
        var key = Assert.Single(archive.Store.List("quotes"), f => f.Key.EndsWith(".json", StringComparison.Ordinal)).Key;
        string manifest = Path.Combine(source, key);
        if (OperatingSystem.IsWindows())
        {
            using (var writer = File.Open(manifest, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                await Assert.ThrowsAnyAsync<IOException>(() => ArchiveSnapshot.CreateAsync(source, target));
            }
        }
        using var held = new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            4096, OperatingSystem.IsWindows() ? FileOptions.DeleteOnClose : FileOptions.None);
        string content = archive.Store.ReadText(key);
        string pin = await ArchiveSnapshot.CreateAsync(source, target);
        var copy = new MarketArchive(target);
        Assert.Equal(pin, copy.SnapshotRevision);
        Assert.Equal(content, copy.Store.ReadText(key));
        Assert.Single(await copy.QuoteTicksAsync(Sample.Btc));
    }
}
