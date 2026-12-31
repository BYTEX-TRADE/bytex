using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Bytex.Data;

/// <summary>Creates a portable, read-only snapshot of a local V2 market archive for replay.</summary>
public static class ArchiveSnapshot
{
    private const string ReceiptKey = "snapshot.json";
    private sealed record Entry(string Key, long Bytes, string Sha256);
    private sealed record Receipt(int Format, string Revision, Entry[] Files);

    /// <summary>Copies the committed streams into a new directory and returns the SHA-256 revision of its inventory.</summary>
    public static async Task<string> CreateAsync(string source, string destination, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        if (ObjectStores.SchemeOf(source) is not null || ObjectStores.SchemeOf(destination) is not null)
        {
            throw new ArgumentException("Archive snapshots require local directory paths.");
        }

        string origin = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (!Directory.Exists(origin)) { throw new DirectoryNotFoundException(origin); }
        if (Contains(origin, target) || Contains(target, origin))
        {
            throw new ArgumentException("Snapshot source and destination must be separate, non-nested directories.");
        }
        RefuseLinks(origin);
        RefuseLinks(target);
        if (Path.Exists(target)) { throw new IOException("Snapshot destination already exists."); }
        ct.ThrowIfCancellationRequested();
        string parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent, ".bytex-snapshot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var input = new LocalObjectStore(origin);
            var output = new LocalObjectStore(staging);
            Entry[] metadata = await MetadataAsync(origin, ct).ConfigureAwait(false);
            if (metadata.Length == 0) { throw new InvalidDataException("No V2 archive metadata found."); }

            if (new MarketArchive(input).RecoveryObjects().Any(item => item.State is "uncommitted" or "invalid-manifest"))
            {
                throw new InvalidDataException("Resolve uncommitted archive segments or invalid manifests before taking a snapshot.");
            }
            var inventory = new List<Entry>(metadata);
            foreach (Entry file in metadata)
            {
                await CopyVerifiedAsync(file, input, output, ct).ConfigureAwait(false);
            }

            // Resolve active segments against the captured manifests. Keep original manifest IDs and ordinals so
            // equal-time events have exactly the same order as in the source, including after consolidation.
            MarketArchive captured = new(output);
            _ = captured.Instruments();
            foreach (CatalogEntry entry in captured.Entries())
            {
                foreach (ArchiveSegment segment in captured.Segments(entry.Kind, entry.Key))
                {
                    Entry file = new(segment.ObjectKey, segment.Bytes, segment.Sha256);
                    await CopyVerifiedAsync(file, input, output, ct).ConfigureAwait(false);
                    inventory.Add(file);
                }
            }

            if (captured.Check().FirstOrDefault() is { } problem)
            {
                throw new InvalidDataException("Snapshot failed archive validation: " + problem);
            }
            var observed = await MetadataAsync(origin, ct).ConfigureAwait(false);
            if (!metadata.SequenceEqual(observed))
            {
                throw new IOException("Archive metadata changed during snapshot creation. Retry with recording and maintenance paused.");
            }

            Entry[] files = [.. inventory.OrderBy(e => e.Key, StringComparer.Ordinal)];
            string revision = Revision(files);
            await output.WriteAsync(ReceiptKey, stream =>
                JsonSerializer.SerializeAsync(stream, new Receipt(1, revision, files), cancellationToken: ct), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await PublishSnapshotAsync(staging, target, ct).ConfigureAwait(false);
            return revision;
        }
        finally
        {
            if (Directory.Exists(staging)) { Directory.Delete(staging, recursive: true); }
        }
    }

    // A Windows reader can briefly block a directory rename after the last file is closed.
    // Retry only publication of this verified snapshot. Never replace an existing revision.
    private static async Task PublishSnapshotAsync(string staging, string target, CancellationToken ct)
    {
        for (int delay = 10; ; delay *= 2)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                Directory.Move(staging, target);
                return;
            }
            catch (IOException e) when (OperatingSystem.IsWindows() && delay <= 160 &&
                (e.HResult & 0xFFFF) is 5 or 32 or 33 && Directory.Exists(staging) && !Path.Exists(target))
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
    }

    private static bool Contains(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static void RefuseLinks(string path)
    {
        for (DirectoryInfo? info = new(path); info is not null; info = info.Parent)
        {
            if (info.LinkTarget is not null || (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            {
                throw new IOException("Linked archive paths must be resolved to their actual location: " + info.FullName);
            }
        }
    }

    private static IEnumerable<string> Keys(string root, string directory)
    {
        foreach (FileSystemInfo member in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            if (member.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException("A link in the archive cannot be snapshotted: " + member.Name);
            }
            if (member is DirectoryInfo)
            {
                foreach (string key in Keys(root, member.FullName)) { yield return key; }
            }
            else
            {
                yield return Path.GetRelativePath(root, member.FullName).Replace(Path.DirectorySeparatorChar, '/');
            }
        }
    }

    // Metadata is published by replacement. Pin the version we opened without
    // blocking atomic replacement or permitting an in-place writer.
    private static FileStream OpenMetadata(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    private static async Task<string> ReadMarkerAsync(string path, CancellationToken ct)
    {
        using StreamReader reader = new(OpenMetadata(path));
        return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
    }

    private static async Task<Entry[]> MetadataAsync(string root, CancellationToken ct)
    {
        List<Entry> result = [];
        string? inventory = null, completion = null;
        foreach (string key in Keys(root, root).Order(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (key == "migration/source-inventory.json")
            {
                inventory = await ReadMarkerAsync(Path.Combine(root, key), ct).ConfigureAwait(false);
                continue;
            }
            if (key == "migration/completed.json")
            {
                completion = await ReadMarkerAsync(Path.Combine(root, key), ct).ConfigureAwait(false);
                continue;
            }
            if (key == ReceiptKey) { throw new InvalidDataException("Source is already a snapshot."); }

            string[] parts = key.Split('/');
            bool marketData = parts[0] is "bars" or "quotes" or "trades" or "book_deltas" or "book_depth" or "funding";
            bool instrument = parts.Length == 2 && parts[0] == "instruments" && parts[1].EndsWith(".json", StringComparison.Ordinal);
            bool emptySpans = parts.Length == 3 && parts[0] == "bars" && parts[2] == "empty-spans.json";
            bool streamObject = marketData && parts.Length == 4 && Guid.TryParseExact(Path.GetFileNameWithoutExtension(parts[3]), "N", out _);
            if (streamObject && parts[2] == "segments" && parts[3].EndsWith(".parquet", StringComparison.Ordinal)) { continue; }
            if (!instrument && !emptySpans && !(streamObject && parts[2] == "commits" && parts[3].EndsWith(".json", StringComparison.Ordinal)))
            {
                throw new InvalidDataException("Unrecognised or unfinished archive object requires review: " + key);
            }

            await using Stream stream = OpenMetadata(Path.Combine(root, key));
            if (emptySpans)
            {
                try
                {
                    using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
                    if (document.RootElement.ValueKind != JsonValueKind.Array)
                    {
                        throw new InvalidDataException($"Expected an empty-span array: {key}");
                    }
                }
                catch (JsonException error) { throw new InvalidDataException($"Invalid empty-span JSON: {key}", error); }
                stream.Position = 0;
            }
            result.Add(new Entry(key, stream.Length, Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false))));
        }
        if (inventory != completion)
        {
            throw new InvalidDataException("Archive migration is incomplete or its completion record does not match the inventory.");
        }
        return [.. result];
    }

    private static async Task CopyVerifiedAsync(Entry file, IObjectStore input, IObjectStore output, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await using Stream source = await input.OpenReadAsync(file.Key, ct).ConfigureAwait(false);
        if (source.Length != file.Bytes) { throw new InvalidDataException("Archive size mismatch: " + file.Key); }
        await output.WriteAsync(file.Key, dest => source.CopyToAsync(dest, ct), ct).ConfigureAwait(false);
        await using Stream copy = await output.OpenReadAsync(file.Key, ct).ConfigureAwait(false);
        if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(copy, ct).ConfigureAwait(false)), file.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Archive checksum mismatch: " + file.Key);
        }
    }

    private static string Revision(Entry[] files) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(files)));

    // Called only during authenticated session creation. The transport's private index is
    // never exposed as an archive. ReplayStore admits exactly the members of the native receipt.
    internal static IObjectStore OpenVault(VaultArchiveStore session, IObjectStore raw, string receiptJson)
    {
        Receipt? receipt = JsonSerializer.Deserialize<Receipt>(receiptJson);
        if (receipt is not { Format: 1, Files.Length: > 0 } ||
            receipt.Revision != session.ExpectedRevision || receipt.Revision != Revision(receipt.Files) ||
            receiptJson != JsonSerializer.Serialize(receipt))
        {
            throw new InvalidDataException("Remote snapshot does not match the requested revision.");
        }
        string? previous = null;
        foreach (Entry file in receipt.Files)
        {
            if (file is null || file.Key == ReceiptKey || string.CompareOrdinal(previous, file.Key) >= 0 ||
                !session.Matches(file.Key, file.Bytes, file.Sha256))
            {
                throw new InvalidDataException("Remote snapshot object mismatch.");
            }
            previous = file.Key;
        }
        return new ReplayStore(raw, receipt.Files, receipt.Revision);
    }

    internal static IObjectStore OpenIfPresent(IObjectStore store, out string? revision)
    {
        if (store is ReplayStore replay)
        {
            revision = replay.Revision;
            return replay;
        }
        if (store is VaultArchiveStore session)
        {
            session.Lifetime.ThrowIfCancellationRequested();
            revision = session.ExpectedRevision;
            return session;
        }
        revision = null;
        bool pinned = store is LocalObjectStore && store.Exists(ReceiptKey);
        if (!pinned) { return store; }
        string raw = store.ReadText(ReceiptKey);
        Receipt receipt;
        try
        {
            receipt = JsonSerializer.Deserialize<Receipt>(raw, ArchiveJournal.Json)
                ?? throw new InvalidDataException("Snapshot receipt is empty.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Invalid snapshot receipt format.", error);
        }
        if (receipt.Format != 1 || receipt.Files is not { Length: > 0 })
        {
            throw new InvalidDataException("Snapshot receipt has no valid inventory.");
        }
        HashSet<string> keys = new(StringComparer.Ordinal);
        for (int i = 0; i < receipt.Files.Length; i++)
        {
            var entry = receipt.Files[i];
            if (entry is null || string.IsNullOrWhiteSpace(entry.Key) || entry.Key == ReceiptKey || entry.Bytes < 0
                || entry.Sha256 is not { Length: 64 } || !entry.Sha256.All(Uri.IsHexDigit))
            {
                throw new InvalidDataException($"Invalid snapshot entry at index {i}.");
            }
            if (!keys.Add(entry.Key)) { throw new InvalidDataException($"Duplicate snapshot entry at index {i}: {entry.Key}"); }
        }
        if (!string.Equals(receipt.Revision, Revision(receipt.Files), StringComparison.Ordinal))
        {
            throw new InvalidDataException("Snapshot inventory did not match its revision.");
        }
        revision = receipt.Revision;
        return new ReplayStore(store, receipt.Files, receipt.Revision);
    }

    // List only captured objects. Normal readers validate segment bytes against the original manifests, while
    // mutable metadata (including instruments and manifests) is validated here before it is handed to a reader.
    private sealed class ReplayStore(IObjectStore source, Entry[] files, string revision) : IObjectStore
    {
        internal string Revision { get; } = revision;
        private readonly Dictionary<string, Entry> _index = files.ToDictionary(e => e.Key, StringComparer.Ordinal);
        public string Location => source.Location;
        public IReadOnlyList<StoredObject> List(string prefix) => [.. files.Where(e => prefix.Length == 0 || e.Key.StartsWith(prefix.TrimEnd('/') + "/", StringComparison.Ordinal)).Select(e => new StoredObject(e.Key, e.Bytes))];
        public bool Exists(string key) => _index.ContainsKey(key);
        public string ReadText(string key)
        {
            byte[] content = ReadMetadata(key);
            using StreamReader reader = new(new MemoryStream(content), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }

        private byte[] ReadMetadata(string key)
        {
            if (!_index.TryGetValue(key, out Entry? entry)) { throw new FileNotFoundException(key); }
            using Stream input = source.OpenReadAsync(key).GetAwaiter().GetResult();
            using MemoryStream copy = new();
            input.CopyTo(copy);
            var bytes = copy.ToArray();
            if (bytes.LongLength != entry.Bytes || Convert.ToHexString(SHA256.HashData(bytes)) != entry.Sha256)
            {
                throw new InvalidDataException("Snapshot metadata changed: " + key);
            }
            return bytes;
        }

        public Task<Stream> OpenReadAsync(string key, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (!_index.ContainsKey(key)) { throw new FileNotFoundException(key); }
            return key.EndsWith(".parquet", StringComparison.Ordinal) ? source.OpenReadAsync(key, ct) : Task.FromResult<Stream>(new MemoryStream(ReadMetadata(key), writable: false));
        }

        private static InvalidOperationException ReadOnly() => new("A pinned archive snapshot is read-only.");
        public void Delete(string key) => throw ReadOnly();
        public void Move(string fromKey, string toKey) => throw ReadOnly();
        public Task WriteAsync(string key, Func<Stream, Task> write, CancellationToken ct = default) => throw ReadOnly();
        public Task WriteTextAsync(string key, string text, CancellationToken ct = default) => throw ReadOnly();
    }
}
