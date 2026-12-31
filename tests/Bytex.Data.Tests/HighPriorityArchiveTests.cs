using Bytex.Core.Serialization;
using Bytex.Data.Tests.Support;

namespace Bytex.Data.Tests;

public sealed partial class S3RequestTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("", "///")]
    [InlineData("catalog", "/")]
    public async Task Issue3117_OnlyListingCanAddressRoot(string prefix, string key)
    {
        var (store, wire) = Store(prefix);
        using (store)
        {
            Assert.Throws<ArgumentException>(() => store.Delete(key));
            Assert.Throws<ArgumentException>(() => store.Exists(key));
            Assert.Throws<ArgumentException>(() => store.ReadText(key));
            Assert.Throws<ArgumentException>(() => store.Move("named", key));
            Assert.Throws<ArgumentException>(() => store.Move(key, "named"));
            await Assert.ThrowsAsync<ArgumentException>(() => store.WriteTextAsync(key, "x"));
            await Assert.ThrowsAsync<ArgumentException>(() => store.OpenReadAsync(key));
            await Assert.ThrowsAsync<ArgumentException>(() => store.WriteAsync(key, _ => throw new InvalidOperationException()));
            Assert.Empty(wire.Requests);
            wire.Response = "<ListBucketResult><IsTruncated>false</IsTruncated></ListBucketResult>";
            Assert.Empty(store.List(key));
            Assert.Equal(HttpMethod.Get, Assert.Single(wire.Requests).Method);
        }
    }
}

public sealed class HighPriorityArchiveTests
{
    [Fact]
    public async Task Issue2889_MigrationReceiptsMustAgreeBeforePublication()
    {
        using TempDirectory temp = new();
        string source = Path.Combine(temp.Root, "source");
        string target = Path.Combine(temp.Root, "target");
        var store = new LocalObjectStore(source);
        await new MarketArchive(store).WriteQuoteTicksAsync([Sample.Quote(1)]);
        await store.WriteTextAsync("migration/source-inventory.json", "[]");
        await store.WriteTextAsync("migration/completed.json", "[{}]");
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveSnapshot.CreateAsync(source, target));
        Assert.False(Directory.Exists(target));
        await store.WriteTextAsync("migration/completed.json", "[]");
        await ArchiveSnapshot.CreateAsync(source, target);
        Assert.Single(await new MarketArchive(target).QuoteTicksAsync(Sample.Btc));
    }

    [Fact]
    public async Task Issue2919_MigrationRejectsSeriesAliasesOnFirstAttemptAndRetry()
    {
        using TempDirectory temp = new();
        var source = new LocalObjectStore(Path.Combine(temp.Root, "in"));
        var target = new LocalObjectStore(Path.Combine(temp.Root, "out"));
        const string legacy = "bars/BTCUSDT.BINANCE-1-MINUTE-LAST-EXTERNAL/empty-spans.json";
        string encoded = $"bars/{ObjectKeyCodec.Encode(Sample.BtcMinute.ToString())}/empty-spans.json";
        await source.WriteTextAsync(legacy, "[[1,2]]");
        await source.WriteTextAsync(encoded, "[[3,4]]");
        for (int i = 0; i < 2; i++)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => LegacyArchiveMigration.ConvertAsync(source, target));
            Assert.False(target.Exists("migration/completed.json"));
            Assert.Equal("[[1,2]]", target.ReadText(encoded));
        }
    }

    [Fact]
    public async Task Issue3050_NoncanonicalStreamCannotLoseSegmentsDuringSnapshot()
    {
        using TempDirectory temp = new();
        string root = Path.Combine(temp.Root, "input");
        string target = Path.Combine(temp.Root, "output");
        var store = new LocalObjectStore(root);
        var archive = new MarketArchive(store);
        await archive.WriteBarsAsync([Sample.Bar(1)]);
        string key = Sample.BtcMinute.ToString();
        string canonical = ObjectKeyCodec.Encode(key);
        string alias = ObjectKeyCodec.Encode(key.Replace("/1/", "/01/", StringComparison.Ordinal));
        Assert.NotEqual(canonical, alias);
        var files = store.List("bars").ToArray();
        foreach (var file in files)
        {
            string name = file.Key.Replace(canonical, alias, StringComparison.Ordinal);
            if (file.Key.EndsWith(".json", StringComparison.Ordinal))
            {
                await store.WriteTextAsync(name, store.ReadText(file.Key).Replace(canonical, alias, StringComparison.Ordinal));
                store.Delete(file.Key);
            }
            else { store.Move(file.Key, name); }
        }

        Assert.NotEmpty(archive.Check());
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveSnapshot.CreateAsync(root, target));
        Assert.False(Directory.Exists(target));
        Assert.Equal(files.Length, store.List("bars").Count);
    }
}
