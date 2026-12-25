using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bytex.Data.Tests;

public sealed class VaultArchiveStoreTests
{
    private static VaultArchiveGrant Grant() => new("https://127.0.0.1:41000/", new string('A', 64),
        new string('B', 64), new string('C', 64), new string('D', 64), new string('E', 64), new string('F', 64),
        DateTimeOffset.UtcNow.AddMinutes(10));

    [Theory]
    [InlineData("https://127.0.0.1:41000/")]
    [InlineData("https://[::1]:41000/")]
    [InlineData("https://192.0.2.3:8443/")]
    [InlineData("https://[2001:db8::1]:8443/")]
    [InlineData("https://vault.example.test:443/")]
    public void Literal_origins_and_DNS_names_preserve_the_explicit_port(string origin)
    {
        Uri parsed = VaultArchiveStore.ValidateGrant(Grant() with { Origin = origin });
        Assert.Equal(origin, parsed.OriginalString);
    }

    [Theory]
    [InlineData("http://127.0.0.1:41000/")]
    [InlineData("https://localhost:41000/")]
    [InlineData("https://127.1:41000/")]
    [InlineData("https://127.0.0.1:041000/")]
    [InlineData("https://127.0.0.1/")]
    [InlineData("https://vault.example.test:0/")]
    [InlineData("https://vault.example.test:443/a/../")]
    [InlineData("https://vault.example.test:443/?token=x")]
    [InlineData("https://vault.example.test:443/#fragment")]
    [InlineData("https://someone@vault.example.test:443/")]
    [InlineData("https://vault.example.test:443/vault/v1/")]
    [InlineData("https://0.0.0.0:443/")]
    [InlineData("https://[::]:443/")]
    [InlineData("https://[fe80::1%253]:443/")]
    [InlineData("https://host_name.example:443/")]
    public void Normalized_aliases_and_non_origin_input_are_refused_locally(string origin)
    {
        var error = Assert.Throws<InvalidDataException>(() => VaultArchiveStore.ValidateGrant(Grant() with { Origin = origin }));
        Assert.DoesNotContain(origin, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Grant_text_and_refusals_do_not_disclose_the_capability()
    {
        var grant = Grant();
        Assert.Equal("VaultArchiveGrant [redacted]", $"{grant}");
        foreach (var invalid in new[]
        {
            grant with { CertificateSha256 = new string('a', 64) },
            grant with { Bearer = new string('b', 64) },
            grant with { Bearer = grant.Bearer + "\r\nignored: value" },
            grant with { Pin = grant.Pin[..63] },
            grant with { ExpectedRevision = "" },
            grant with { SourceDigest = new string('X', 64) },
            grant with { Generation = new string('F', 65) },
            grant with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1) },
            grant with { ExpiresAt = DateTimeOffset.UtcNow.AddHours(25) },
        })
        {
            var error = Assert.Throws<InvalidDataException>(() => VaultArchiveStore.ValidateGrant(invalid));
            Assert.DoesNotContain(invalid.Bearer, error.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Cancellation_precedes_transport_creation()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            VaultArchiveStore.OpenAsync(Grant(), new CancellationToken(canceled: true)));
    }

    private static JsonObject Inventory(VaultArchiveGrant grant) => JsonSerializer.SerializeToNode(new
    {
        Version = 2,
        BlockBytes = 65536,
        grant.SourceDigest,
        grant.Generation,
        grant.ExpiresAt,
        Objects = new[]
        {
            new
            {
                Key = "bars/bx-candle%3Av2%2FSIM%2FBTC/segments/1234567890abcdef1234567890abcdef.parquet",
                Size = 65537, Sha256 = new string('A', 64), Blocks = new[] { new string('B', 64), new string('C', 64) },
            },
            new { Key = "instruments/btc.json", Size = 1, Sha256 = new string('D', 64), Blocks = new[] { new string('D', 64) } },
            new { Key = "snapshot.json", Size = 1, Sha256 = new string('E', 64), Blocks = new[] { new string('E', 64) } },
        },
    })!.AsObject();

    private static VaultArchiveGrant Pinned(VaultArchiveGrant grant, byte[] bytes) =>
        grant with { Pin = Convert.ToHexString(SHA256.HashData(bytes)) };

    [Fact]
    public void Content_pin_and_grant_generation_source_and_deadline_are_independent_requirements()
    {
        var grant = Grant();
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(Inventory(grant));
        var pinned = Pinned(grant, bytes);
        var objects = VaultArchiveStore.ParseManifest(pinned, bytes);
        Assert.Equal(3, objects.Length);
        Assert.Equal(2, objects[0].Blocks.Length);
        Assert.Equal("snapshot.json", objects[^1].Key);
        Assert.Throws<InvalidDataException>(() => VaultArchiveStore.ParseManifest(pinned, [.. bytes, (byte)' ']));
        Assert.Throws<InvalidDataException>(() => VaultArchiveStore.ParseManifest(pinned with { SourceDigest = grant.Generation }, bytes));
        Assert.Throws<InvalidDataException>(() => VaultArchiveStore.ParseManifest(pinned with { Generation = grant.SourceDigest }, bytes));
        Assert.Throws<InvalidDataException>(() => VaultArchiveStore.ParseManifest(pinned with { ExpiresAt = grant.ExpiresAt.AddTicks(1) }, bytes));
    }

    [Fact]
    public void Even_correctly_pinned_bytes_cannot_relax_inventory_limits_or_key_rules()
    {
        var grant = Grant();
        void Refuse(Action<JsonObject> edit)
        {
            JsonObject manifest = Inventory(grant);
            edit(manifest);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(manifest);
            Assert.Throws<InvalidDataException>(() => VaultArchiveStore.ParseManifest(Pinned(grant, bytes), bytes));
        }

        Refuse(m => m["Version"] = 1);
        Refuse(m => m["BlockBytes"] = 32768);
        Refuse(m => m["Extra"] = true);
        Refuse(m => m["Objects"]!.AsArray().RemoveAt(2));
        Refuse(m => m["Objects"]![0]!["Key"] = "bars/../empty-spans.json");
        Refuse(m => m["Objects"]![0]!["Key"] = "bars/btc/segments/random.parquet");
        Refuse(m => m["Objects"]![0]!["Key"] = "private/config.json");
        Refuse(m => m["Objects"]![0]!["Key"] = "instruments/btc.json");
        Refuse(m => m["Objects"]![0]!["Key"] = "instruments/z.json");
        Refuse(m => m["Objects"]![0]!["Size"] = 0);
        Refuse(m => m["Objects"]![0]!["Size"] = 65536);
        Refuse(m => m["Objects"]![0]!["Size"] = long.MaxValue);
        Refuse(m => m["Objects"]![0]!["Blocks"]![1] = new string('a', 64));
        Refuse(m => m["Objects"]![1]!["Blocks"]![0] = new string('B', 64));
        Refuse(m => m["Objects"]![2]!["Size"] = 262145);

        byte[] duplicate = Encoding.UTF8.GetBytes("{\"Version\":2," + Inventory(grant).ToJsonString()[1..]);
        Assert.Throws<InvalidDataException>(() => VaultArchiveStore.ParseManifest(Pinned(grant, duplicate), duplicate));
    }

    [Fact]
    public void Null_inputs_and_whitespace_only_manifest_key_segments_are_rejected()
    {
        var grant = Grant();
        Assert.Throws<ArgumentNullException>(() => VaultArchiveStore.ValidateGrant(null!));
        Assert.Throws<ArgumentNullException>(() => VaultArchiveStore.ParseManifest(null!, [1]));
        Assert.Throws<ArgumentNullException>(() => VaultArchiveStore.ParseManifest(grant, null!));

        foreach (string badKey in new[]
        {
            "bars/   /empty-spans.json",
            "bars/   /segments/1234567890abcdef1234567890abcdef.parquet",
            "instruments/   .json",
        })
        {
            JsonObject manifest = Inventory(grant);
            manifest["Objects"]![badKey.StartsWith("instruments/", StringComparison.Ordinal) ? 1 : 0]!["Key"] = badKey;
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(manifest);
            Assert.Throws<InvalidDataException>(() => VaultArchiveStore.ParseManifest(Pinned(grant, bytes), bytes));
        }
    }
}
