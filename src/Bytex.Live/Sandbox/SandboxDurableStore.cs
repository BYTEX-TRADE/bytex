using System.Security.Cryptography;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model.Events;
using Bytex.Core.Serialization;

namespace Bytex.Live.Sandbox;

internal sealed record SandboxDurableDocument(int Version, string Scope, string Metadata, SimulatedVenueSnapshot Venue,
    IReadOnlyList<IReadOnlyList<SimulatedEventSnapshot>> HostOrders, IReadOnlyList<IReadOnlyList<OrderFilled>> HostPositions, string? ContentSha256 = null);

// A venue recovery checkpoint, separate from NodeStore's best-effort history and actor-state saves.
internal sealed class SandboxDurableStore : IDisposable
{
    private const int MaximumBytes = 32 * 1024 * 1024;
    private readonly object _gate = new();
    private bool _disposed;
    private readonly FileStream _lease;
    private readonly string _path;
    private readonly string _scope;
    private bool _failed;
    private readonly bool _firstOwner;
    internal string Scope => _scope;
    internal SandboxDurableStore(string directory, string scope, string accountIdentity)
    {
        _scope = scope; Directory.CreateDirectory(directory);
        string name = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(accountIdentity)));
        _path = Path.Combine(directory, name + ".json");
        _lease = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            string ownerPath = _path + ".owner";
            _firstOwner = !File.Exists(ownerPath) && !File.Exists(_path) && !Directory.Exists(_path);
            if (!File.Exists(ownerPath))
            {
                byte[] owner = System.Text.Encoding.UTF8.GetBytes(scope);
                if (owner.Length > 4096) { throw new InvalidDataException("Sandbox ownership scope is too large."); }
                using FileStream stream = new(ownerPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
                stream.Write(owner); stream.Flush(flushToDisk: true);
            }
            else
            {
                if (new FileInfo(ownerPath).Length > 4096 || File.ReadAllText(ownerPath) != scope)
                { throw new InvalidDataException("Sandbox checkpoint account is owned by a different runtime scope."); }
            }
        }
        catch { _lease.Dispose(); throw; }
    }
    internal SandboxDurableDocument? Read()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return ReadCore();
        }
    }

    private SandboxDurableDocument? ReadCore()
    {
        if (_failed) { throw new IOException("Sandbox durable owner requires recovery."); }
        if (Directory.Exists(_path)) { throw new InvalidDataException("Sandbox checkpoint path is not a file."); }
        if (!File.Exists(_path))
        {
            if (!_firstOwner) { throw new InvalidDataException("Sandbox owned account has lost its durable checkpoint."); }
            return null;
        }
        using FileStream stream = new(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > MaximumBytes) { throw new InvalidDataException("Invalid sandbox checkpoint length."); }
        var document = JsonSerializer.Deserialize<SandboxDurableDocument>(stream, BytexJson.Strict)
            ?? throw new InvalidDataException("Missing sandbox checkpoint.");
        if (document.HostOrders is null || document.HostPositions is null
            || document.HostOrders.Any(group => group is null) || document.HostPositions.Any(group => group is null)
            || document.Venue is not { Balances: not null, Positions: not null, Orders: not null, Owners: not null })
        {
            throw new InvalidDataException("A required sandbox checkpoint collection is missing.");
        }
        if (document.Version != 1 || document.Scope != _scope || document.HostOrders.Count > 100000 || document.HostPositions.Count > 100000)
        { throw new InvalidDataException("Sandbox checkpoint scope/version/bounds mismatch."); }
        if (document.ContentSha256 is null || !StringComparer.Ordinal.Equals(document.ContentSha256, Digest(document)))
        {
            throw new InvalidDataException("Sandbox checkpoint content digest mismatch.");
        }
        return document;
    }
    private static string Digest(SandboxDurableDocument document) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(document with { ContentSha256 = null }, BytexJson.Options)));

    internal void Save(SandboxDurableDocument document)
    {
        // Hold the lease through the final rename, even when shutdown races with a callback.
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            SaveCore(document);
        }
    }

    private void SaveCore(SandboxDurableDocument document)
    {
        if (_failed) { throw new IOException("Sandbox durable owner requires recovery."); }
        if (document.Scope != _scope || document.Version != 1 || document.HostOrders.Count > 100000 || document.HostPositions.Count > 100000)
        { throw new InvalidDataException("Sandbox checkpoint scope/version/bounds mismatch."); }
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document with { ContentSha256 = Digest(document) }, BytexJson.Options);
        if (bytes.Length > MaximumBytes)
        { throw new InvalidDataException("Sandbox checkpoint exceeds its exact scope or bounds."); }
        string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
            { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(temporary, _path, overwrite: true);
                    break;
                }
                catch (Exception error) when (OperatingSystem.IsWindows() && attempt < 3 &&
                    (error is UnauthorizedAccessException || error is IOException && (error.HResult & 0xFFFF) is 32 or 33))
                {
                    // Windows readers can briefly hold the target against replacement. Retry the
                    // same fully flushed checkpoint before marking the durable venue unavailable.
                    Thread.Sleep(20 * (attempt + 1));
                }
            }
        }
        catch { _failed = true; throw; }
        finally { if (File.Exists(temporary)) { File.Delete(temporary); } }
    }
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _lease.Dispose();
        }
    }
}
