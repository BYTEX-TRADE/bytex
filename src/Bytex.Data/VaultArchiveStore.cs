using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bytex.Data;

/// <summary>A short-lived read grant supplied by the caller over a private channel.</summary>
public sealed record VaultArchiveGrant(string Origin, string CertificateSha256, string Bearer, string Pin,
    string ExpectedRevision, string SourceDigest, string Generation, DateTimeOffset ExpiresAt)
{
    public override string ToString() => "VaultArchiveGrant [redacted]";
}

/// <summary>
/// A single immutable Vault generation. The transport pin authenticates the block index and
/// the independently supplied native snapshot revision determines which objects can be read.
/// </summary>
public sealed class VaultArchiveStore : IObjectStore, IDisposable
{
    private const int BlockSize = 64 * 1024;
    private const int MaxManifest = 1024 * 1024;
    private const int MaxText = 256 * 1024;
    private const int MaxObjects = 2048;
    private const int MaxBlocks = 8192;
    private const string Receipt = "snapshot.json";

    internal sealed record BlockObject(string Key, long Size, string Sha256, string[] Blocks);
    private sealed record Inventory(int Version, int BlockBytes, string SourceDigest, string Generation,
        DateTimeOffset ExpiresAt, BlockObject[] Objects);

    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 8,
    };

    private readonly VaultArchiveGrant _grant;
    private readonly HttpClient _client;
    private readonly CancellationTokenSource _closed;
    private readonly Dictionary<string, (int Index, BlockObject File)> _objects = new(StringComparer.Ordinal);
    private IObjectStore? _verified;
    private int _disposed;

    /// <summary>Exact verified native inventory for the execution receipt, without market data or grant.</summary>
    public ReadOnlyMemory<byte> SnapshotReceipt { get; private set; }
    public string Location => "vault://" + Pin;
    public string Pin => _grant.Pin;
    public string ExpectedRevision => _grant.ExpectedRevision;
    public string SourceDigest => _grant.SourceDigest;
    public string Generation => _grant.Generation;
    public DateTimeOffset ExpiresAt => _grant.ExpiresAt;

    /// <summary>Cancelled on grant expiry, caller shutdown, host or integrity failure, and disposal.</summary>
    public CancellationToken Lifetime { get; }

    private VaultArchiveStore(VaultArchiveGrant grant, Uri origin, CancellationToken ct)
    {
        _grant = grant;
        byte[] certificate = Convert.FromHexString(grant.CertificateSha256);
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ActivityHeadersPropagator = null,
            MaxConnectionsPerServer = 4,
            MaxResponseDrainSize = 0,
            SslOptions = new()
            {
                CertificateChainPolicy = new X509ChainPolicy
                {
                    DisableCertificateDownloads = true,
                    RevocationMode = X509RevocationMode.NoCheck,
                },
                RemoteCertificateValidationCallback = (_, peer, _, _) => peer is not null &&
                    CryptographicOperations.FixedTimeEquals(certificate, peer.GetCertHash(HashAlgorithmName.SHA256)),
            },
        };
        _client = new HttpClient(handler) { BaseAddress = new Uri(origin, "/vault/v2/") };
        _closed = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Lifetime = _closed.Token;
        TimeSpan remaining = grant.ExpiresAt - DateTimeOffset.UtcNow;
        _closed.CancelAfter(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
    }

    /// <summary>Authenticate both inventories before allowing any application reads. The token scopes the session.</summary>
    public static async Task<VaultArchiveStore> OpenAsync(VaultArchiveGrant grant, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(grant);
        ct.ThrowIfCancellationRequested();
        Uri origin = ValidateGrant(grant);
        var session = new VaultArchiveStore(grant, origin, ct);
        try
        {
            BlockObject[] objects = await session.ManifestAsync(ct).ConfigureAwait(false);
            for (int i = 0; i < objects.Length; i++)
            {
                session._objects.Add(objects[i].Key, (i, objects[i]));
            }

            var raw = new Transport(session);
            await using Stream stream = await raw.OpenReadAsync(Receipt, ct).ConfigureAwait(false);
            byte[] bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
            if (!session.Matches(Receipt, bytes.Length, Hash(bytes)))
            {
                throw new InvalidDataException("Vault receipt digest mismatch.");
            }
            session._verified = ArchiveSnapshot.OpenVault(session, raw, new UTF8Encoding(false, true).GetString(bytes));
            session.SnapshotReceipt = bytes;
            session.Check();
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    internal static Uri ValidateGrant(VaultArchiveGrant grant)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (grant.ExpiresAt <= now || grant.ExpiresAt > now.AddHours(24) ||
            !IsDigest(grant.CertificateSha256) || !IsDigest(grant.Bearer) || !IsDigest(grant.Pin) ||
            !IsDigest(grant.ExpectedRevision) || !IsDigest(grant.SourceDigest) || !IsDigest(grant.Generation))
        {
            throw new InvalidDataException("Invalid or expired Vault grant.");
        }

        // Compare with the original spelling, as Uri normalizes user input, dot segments and IP aliases.
        if (grant.Origin is not { Length: > 0 and <= 300 } || grant.Origin.Contains('%') ||
            !Uri.TryCreate(grant.Origin, UriKind.Absolute, out Uri? origin) || origin.Scheme != Uri.UriSchemeHttps ||
            origin.Port <= 0 || grant.Origin != FormattableString.Invariant($"https://{origin.Host}:{origin.Port}/") ||
            !ValidHost(origin))
        {
            throw new InvalidDataException("Expected a canonical HTTPS Vault origin with an explicit port.");
        }
        return origin;
    }

    private static bool ValidHost(Uri origin) => origin.HostNameType switch
    {
        UriHostNameType.IPv4 => origin.Host != "0.0.0.0",
        UriHostNameType.IPv6 => IPAddress.TryParse(origin.Host.Trim('[', ']'), out IPAddress? ip)
            && !ip.Equals(IPAddress.IPv6Any)
            && !(ip.IsIPv4MappedToIPv6 && ip.MapToIPv4().Equals(IPAddress.Any)),
        UriHostNameType.Dns => !origin.IsLoopback
            && !origin.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            && origin.Host.Length <= 253
            && origin.Host.Split('.').All(label => label.Length is > 0 and <= 63
                && label[0] != '-' && label[^1] != '-' && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')),
        _ => false,
    };

    /// <summary>Require the same host to serve this exact pin again before accepting a run.</summary>
    public async Task RevalidateAsync(CancellationToken ct = default)
    {
        _ = await ManifestAsync(ct).ConfigureAwait(false);
        Check();
    }

    private async Task<BlockObject[]> ManifestAsync(CancellationToken ct)
    {
        byte[] bytes = await FetchAsync(Pin, MaxManifest, null, ct).ConfigureAwait(false);
        try { return ParseManifest(_grant, bytes); }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal static BlockObject[] ParseManifest(VaultArchiveGrant grant, byte[] bytes)
    {
        if (bytes.Length is 0 or > MaxManifest || Hash(bytes) != grant.Pin)
        {
            throw new InvalidDataException("Vault manifest digest mismatch.");
        }
        Inventory? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<Inventory>(bytes, ManifestOptions);
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Malformed Vault manifest.");
        }
        if (manifest is not { Version: 2, BlockBytes: BlockSize, Objects.Length: > 1 and <= MaxObjects } ||
            manifest.SourceDigest != grant.SourceDigest || manifest.Generation != grant.Generation ||
            manifest.ExpiresAt != grant.ExpiresAt || manifest.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            throw new InvalidDataException("Vault manifest does not match the grant.");
        }

        string? last = null;
        int blocks = 0;
        foreach (BlockObject file in manifest.Objects)
        {
            if (file is null || file.Key is null || !IsPublic(file.Key) || string.CompareOrdinal(last, file.Key) >= 0 ||
                file.Size <= 0 || file.Size > (long)BlockSize * MaxBlocks ||
                (file.Key.EndsWith(".json", StringComparison.Ordinal) && file.Size > MaxText) ||
                file.Blocks is null || file.Blocks.Length != (file.Size + BlockSize - 1) / BlockSize ||
                (blocks += file.Blocks.Length) > MaxBlocks || !IsDigest(file.Sha256) || !file.Blocks.All(IsDigest) ||
                (file.Blocks.Length == 1 && file.Blocks[0] != file.Sha256))
            {
                throw new InvalidDataException("Invalid Vault object or block list.");
            }
            last = file.Key;
        }
        if (!manifest.Objects.Any(o => o.Key == Receipt)) { throw new InvalidDataException("Missing Vault snapshot receipt."); }
        return manifest.Objects;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static bool IsDigest(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitUpper);

    // Keys remain opaque. Only the authenticated pin and numeric indexes become request paths.
    private static bool IsPublic(string key)
    {
        if (key == Receipt) { return true; }
        if (key.Length is 0 or > 1024 || key.Contains('\\') || key.Contains(':') || key.Any(char.IsControl)) { return false; }
        string[] parts = key.Split('/');
        if (parts.Any(s => s.Length == 0 || s.StartsWith('.'))) { return false; }
        if (parts is ["instruments", var name]) { return name.EndsWith(".json", StringComparison.Ordinal); }
        if (parts is ["bars", _, "empty-spans.json"]) { return true; }
        if (parts.Length != 4 || parts[0] is not ("bars" or "trades" or "quotes" or "funding" or "book_depth" or "book_deltas"))
        {
            return false;
        }
        string file = parts[3];
        return file.Length > 32 && Guid.TryParseExact(file.AsSpan(0, 32), "N", out _) &&
            (parts[2], file[32..]) is ("segments", ".parquet") or ("commits", ".json");
    }

    private async Task<byte[]> FetchAsync(string route, int max, string? blockDigest, CancellationToken ct)
    {
        Check();
        ct.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Lifetime, ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get, route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _grant.Bearer);
        request.Headers.Add("X-Bytex-Vault-Read-Version", "2");
        try
        {
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token)
                .ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new HttpRequestException("Vault request failed.", null, response.StatusCode);
            }
            if (!response.Headers.TryGetValues("X-Bytex-Vault-Read-Version", out var versions) ||
                !versions.SequenceEqual(["2"], StringComparer.Ordinal))
            {
                throw new InvalidDataException("Unverified Vault read version.");
            }
            if (response.Headers.TransferEncoding.Count != 0 || response.Content.Headers.ContentEncoding.Count != 0 ||
                response.Content.Headers.ContentLength is not long size || size <= 0 || size > max || (blockDigest is not null && size != max))
            {
                throw new InvalidDataException("Unexpected Vault response size or encoding.");
            }
            byte[] result = new byte[(int)size];
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            await stream.ReadExactlyAsync(result, limit.Token).ConfigureAwait(false);
            if (blockDigest is not null && Hash(result) != blockDigest)
            {
                throw new InvalidDataException("Vault block digest mismatch.");
            }
            limit.Token.ThrowIfCancellationRequested();
            Check();
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || Lifetime.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException error)
        {
            Dispose();
            throw new HttpRequestException("Vault request failed.", null, error.StatusCode);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void Check()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        Lifetime.ThrowIfCancellationRequested();
        if (DateTimeOffset.UtcNow >= ExpiresAt)
        {
            Dispose();
            throw new InvalidDataException("Vault grant expired.");
        }
    }

    internal bool Matches(string key, long bytes, string sha256)
    {
        Check();
        return _objects.TryGetValue(key, out var item) && item.File.Size == bytes && item.File.Sha256 == sha256;
    }

    private IObjectStore Archive
    {
        get
        {
            Check();
            return _verified ?? throw new InvalidOperationException("Vault receipt is not verified.");
        }
    }

    public IReadOnlyList<StoredObject> List(string prefix) => Archive.List(prefix);
    public bool Exists(string key) => Archive.Exists(key);

    public string ReadText(string key)
    {
        if (!key.EndsWith(".json", StringComparison.Ordinal)) { throw new InvalidDataException("Expected Vault metadata."); }
        return Archive.ReadText(key);
    }

    public Task<Stream> OpenReadAsync(string key, CancellationToken ct = default) => Archive.OpenReadAsync(key, ct);
    public void Delete(string key) => throw new NotSupportedException();
    public void Move(string fromKey, string toKey) => throw new NotSupportedException();
    public Task WriteAsync(string key, Func<Stream, Task> write, CancellationToken ct = default) => throw new NotSupportedException();
    public Task WriteTextAsync(string key, string text, CancellationToken ct = default) => throw new NotSupportedException();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) { return; }
        try { _closed.Cancel(); }
        finally
        {
            _client.Dispose();
            _closed.Dispose();
        }
    }

    // Only the bootstrap and ArchiveSnapshot's verified replay view can reach this transport.
    private sealed class Transport(VaultArchiveStore owner) : IObjectStore
    {
        public string Location => owner.Location;
        public Task<Stream> OpenReadAsync(string key, CancellationToken ct = default)
        {
            owner.Check();
            ct.ThrowIfCancellationRequested();
            if (!owner._objects.TryGetValue(key, out var item)) { throw new FileNotFoundException("Missing Vault object."); }
            return Task.FromResult<Stream>(new BlockStream(owner, item.Index, item.File));
        }

        public IReadOnlyList<StoredObject> List(string prefix) => throw new NotSupportedException();
        public bool Exists(string key) => throw new NotSupportedException();
        public string ReadText(string key) => throw new NotSupportedException();
        public void Delete(string key) => throw new NotSupportedException();
        public void Move(string fromKey, string toKey) => throw new NotSupportedException();
        public Task WriteAsync(string key, Func<Stream, Task> write, CancellationToken ct = default) => throw new NotSupportedException();
        public Task WriteTextAsync(string key, string text, CancellationToken ct = default) => throw new NotSupportedException();
    }

    // Seek performs no I/O. Reads retain one verified block, and failure leaves the cursor unchanged.
    private sealed class BlockStream(VaultArchiveStore owner, int id, BlockObject file) : Stream
    {
        private readonly CancellationTokenSource _closed = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
        private int _disposed;
        private int _block = -1;
        private byte[] _buffer = [];
        private long _position;
        public override bool CanRead => !_closed.IsCancellationRequested;
        public override bool CanSeek => CanRead;
        public override bool CanWrite => false;
        public override long Length => file.Size;
        public override long Position { get => _position; set => Seek(value, SeekOrigin.Begin); }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(!CanSeek, this);
            owner.Check();
            long start = origin switch
            {
                SeekOrigin.Begin => 0, SeekOrigin.End => Length, SeekOrigin.Current => _position,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if (offset < -start || offset > Length - start) { throw new IOException("Seek outside Vault object."); }
            return _position = start + offset;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> target, CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(!CanRead, this);
            owner.Check();
            ct.ThrowIfCancellationRequested();
            if (_position == Length || target.IsEmpty) { return 0; }
            int index = (int)(_position / BlockSize);
            if (index != _block)
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _closed.Token);
                int expected = (int)Math.Min(BlockSize, Length - (long)index * BlockSize);
                string route = FormattableString.Invariant($"{owner.Pin}/{id}/{index}");
                byte[] data = await owner.FetchAsync(route, expected, file.Blocks[index], linked.Token)
                    .ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
                _buffer = data;
                _block = index;
            }
            int offset = (int)(_position % BlockSize);
            int length = Math.Min(target.Length, _buffer.Length - offset);
            _buffer.AsMemory(offset, length).CopyTo(target);
            _position += length;
            return length;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _closed.Cancel();
                _closed.Dispose();
                _buffer = [];
            }
            base.Dispose(disposing);
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
