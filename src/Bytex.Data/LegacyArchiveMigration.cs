using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Core.Migration;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Parquet.Serialization;

namespace Bytex.Data;

/// <summary>Explicit, resumable conversion into a separate archive. Never alters source objects.</summary>
public static class LegacyArchiveMigration
{
    private const string NativeOwnerLock = ".native-archives/.archive-owner.lock";

    private sealed record Input(string Key, string Hash);

    public static async Task<int> ConvertAsync(IObjectStore source, IObjectStore destination, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        // URI schemes are case-insensitive. Keep the case of remote object keys.
        static string CanonicalLocation(string location)
        {
            string path = location.Replace('\\', '/').TrimEnd('/');
            int separator = path.IndexOf("://", StringComparison.Ordinal);
            return separator < 0 ? path : path[..separator].ToLowerInvariant() + path[separator..];
        }

        string from = CanonicalLocation(source.Location);
        string to = CanonicalLocation(destination.Location);
        StringComparison comparison = from.Contains("://", StringComparison.Ordinal) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (from.Equals(to, comparison) || from.StartsWith(to + "/", comparison) || to.StartsWith(from + "/", comparison))
        {
            throw new ArgumentException("Migration requires separate, non-nested source and destination stores.");
        }
        // Internal catalogs retain an empty ownership file after their first write. Hold a shared read
        // handle for the entire conversion. An active or subsequent exclusive native writer must wait.
        using FileStream? nativeLock = OpenNativeOwnerLock(source);
        List<Input> inputs = [];
        foreach (StoredObject file in source.List(string.Empty).OrderBy(o => o.Key, StringComparer.Ordinal))
        {
            if (file.Key.StartsWith(".native-archives/", StringComparison.Ordinal)
                && (file.Key != NativeOwnerLock || nativeLock is null))
            {
                throw new InvalidDataException("This catalog contains private native archive evidence. Preserve the original and review it before conversion.");
            }
            await using Stream stream = await source.OpenReadAsync(file.Key, ct).ConfigureAwait(false);
            inputs.Add(new Input(file.Key, Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false))));
        }
        string inventory = JsonSerializer.Serialize(inputs);
        const string inventoryKey = "migration/source-inventory.json";
        if (destination.Exists(inventoryKey))
        {
            if (destination.ReadText(inventoryKey) != inventory) { throw new InvalidDataException("Migration source changed since the checkpoint; use a new destination."); }
        }
        else
        {
            if (destination.List(string.Empty).Count != 0) { throw new InvalidDataException("A new migration destination must be empty."); }
            await AtomicTextAsync(destination, inventoryKey, inventory, ct).ConfigureAwait(false);
        }
        const string completionKey = "migration/completed.json";
        bool completed = destination.Exists(completionKey);
        if (completed && destination.ReadText(completionKey) != inventory)
        {
            throw new InvalidDataException("Migration completion does not match the source inventory.");
        }

        int converted = 0;
        HashSet<string> definitions = new(destination is LocalObjectStore && OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (Input input in inputs)
        {
            string[] parts = input.Key.Split('/');
            if (input.Key == NativeOwnerLock && nativeLock is not null)
            {
                // Its hash stays in the inventory as evidence. A lock has no representation in V2.
                continue;
            }
            if (parts.Length == 2 && parts[0] == "instruments" && input.Key.EndsWith(".json", StringComparison.Ordinal))
            {
                JsonObject obj = JsonNode.Parse(await ReadTextAsync(source, input, ct).ConfigureAwait(false))?.AsObject()
                    ?? throw new JsonException("Empty instrument.");
                Rename(obj, "id", "id");
                string oldId = obj["id"]?.GetValue<string>() ?? throw new JsonException("Instrument id missing.");
                string id = Market(oldId).Value;
                obj["id"] = id;
                Rename(obj, "tsEvent", "eventTime");
                Rename(obj, "tsInit", "createdTime");
                string json = obj.ToJsonString();
                _ = InstrumentJson.ReadStored(json);
                string key = "instruments/" + Bytex.Core.Serialization.ObjectKeyCodec.Encode(id) + ".json";
                if (!definitions.Add(key))
                {
                    throw new InvalidDataException($"Multiple legacy definitions map to '{key}'. Resolve the source conflict before migration.");
                }

                await AtomicTextAsync(destination, key, json, ct).ConfigureAwait(false);
                converted++;
            }
            else if (parts.Length == 3 && parts[0] == "bars" && parts[2] == "empty-spans.json")
            {
                string key = Candle(DecodeLegacyName(parts[1])).ToString();
                string json = await ReadTextAsync(source, input, ct).ConfigureAwait(false);
                using JsonDocument checkedJson = JsonDocument.Parse(json);
                string destinationKey = "bars/" + Bytex.Core.Serialization.ObjectKeyCodec.Encode(key) + "/empty-spans.json";
                if (!definitions.Add(destinationKey))
                {
                    throw new InvalidDataException($"Multiple empty-span records map to '{destinationKey}'. Resolve the source conflict before migration.");
                }
                await AtomicTextAsync(destination, destinationKey, json, ct).ConfigureAwait(false);
                converted++;
            }
            else if (parts.Length == 3 && input.Key.EndsWith(".parquet", StringComparison.Ordinal))
            {
                string identity = DecodeLegacyName(parts[1]);
                string key = parts[0] == "bars" ? Candle(identity).ToString() : Market(identity).Value;
                string prefix = parts[0] + "/" + Bytex.Core.Serialization.ObjectKeyCodec.Encode(key);
                string commitId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input.Key)))[..32].ToLowerInvariant();
                ArchiveJournal journal = new(destination);
                await using Stream stream = await ReadVerifiedAsync(source, input, ct).ConfigureAwait(false);
                var decoded = await ParquetSerializer.DeserializeUntypedAsync(stream, cancellationToken: ct).ConfigureAwait(false);
                List<JsonObject> rows = [];
                foreach (var row in decoded.Data)
                {
                    JsonObject obj = JsonSerializer.SerializeToNode(row)?.AsObject() ?? throw new JsonException("Empty row.");
                    Rename(obj, "TsEvent", "EventTime");
                    Rename(obj, "TsInit", "CreatedTime");
                    if (obj["EventTime"] is null || obj["CreatedTime"] is null) { throw new InvalidDataException("Both timestamp columns are required."); }
                    rows.Add(obj);
                }
                MarketKey market = parts[0] == "bars" ? default : MarketKey.Parse(key);
                switch (parts[0])
                {
                    case "quotes":
                        await ImportAsync<MarketArchive.QuoteRow>(journal, prefix, rows, r => r.CreatedTime,
                            r => MarketArchive.QuoteRow.From(r.ToTick(market)), commitId, input.Hash, ct).ConfigureAwait(false);
                        break;
                    case "trades":
                        await ImportAsync<MarketArchive.TradeRow>(journal, prefix, rows, r => r.CreatedTime,
                            r => MarketArchive.TradeRow.From(r.ToTick(market)), commitId, input.Hash, ct).ConfigureAwait(false);
                        break;
                    case "bars":
                        CandleSeries series = CandleSeries.Parse(key);
                        await ImportAsync<MarketArchive.BarRow>(journal, prefix, rows, r => r.CreatedTime,
                            r => MarketArchive.BarRow.From(r.ToBar(series)), commitId, input.Hash, ct).ConfigureAwait(false);
                        break;
                    case "book_deltas":
                        await ImportAsync<MarketArchive.StoredDeltaRow>(journal, prefix, rows, r => r.CreatedTime,
                            r => MarketArchive.StoredDeltaRow.From(r.ToDelta(market)), commitId, input.Hash, ct).ConfigureAwait(false);
                        break;
                    case "book_depth":
                        await ImportAsync<MarketArchive.DepthRow>(journal, prefix, rows, r => r.CreatedTime,
                            r => MarketArchive.DepthRow.From(r.ToDepth(market)), commitId, input.Hash, ct).ConfigureAwait(false);
                        break;
                    case "funding":
                        await ImportAsync<MarketArchive.FundingRow>(journal, prefix, rows, r => r.CreatedTime,
                            r => MarketArchive.FundingRow.From(r.ToUpdate(market)), commitId, input.Hash, ct).ConfigureAwait(false);
                        break;
                    default: throw new InvalidDataException($"Unsupported legacy data kind: {parts[0]}");
                }
                converted++;
            }
            else { throw new InvalidDataException($"Unrecognised source object must be reviewed, not silently discarded: {input.Key}"); }
            await using Stream current = await source.OpenReadAsync(input.Key, ct).ConfigureAwait(false);
            if (Convert.ToHexString(await SHA256.HashDataAsync(current, ct).ConfigureAwait(false)) != input.Hash)
            {
                throw new InvalidDataException("Source changed while being converted; destination must not be accepted.");
            }
        }
        if (!inputs.Select(input => input.Key).SequenceEqual(
                source.List(string.Empty).Select(file => file.Key).Order(StringComparer.Ordinal), StringComparer.Ordinal))
        {
            throw new InvalidDataException("Source objects changed during conversion. Repeat with an offline source and a fresh destination.");
        }
        if (!completed)
        {
            await AtomicTextAsync(destination, completionKey, inventory, ct).ConfigureAwait(false);
        }
        return converted;
    }

    // Decode the very bytes checked against the inventory. Checking a later
    // opening of the key cannot establish what was used to publish the rows.
    private static async Task<MemoryStream> ReadVerifiedAsync(IObjectStore source, Input input, CancellationToken ct)
    {
        await using Stream stream = await source.OpenReadAsync(input.Key, ct).ConfigureAwait(false);
        MemoryStream copy = new(checked((int)stream.Length));
        try
        {
            await stream.CopyToAsync(copy, ct).ConfigureAwait(false);
            if (Convert.ToHexString(SHA256.HashData(copy.GetBuffer().AsSpan(0, checked((int)copy.Length)))) != input.Hash)
            {
                throw new InvalidDataException($"Source changed before conversion: {input.Key}");
            }

            copy.Position = 0;
            return copy;
        }
        catch
        {
            copy.Dispose();
            throw;
        }
    }

    private static async Task<string> ReadTextAsync(IObjectStore source, Input input, CancellationToken ct)
    {
        await using MemoryStream data = await ReadVerifiedAsync(source, input, ct).ConfigureAwait(false);
        using StreamReader reader = new(data, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
    }

    private static FileStream? OpenNativeOwnerLock(IObjectStore source)
    {
        if (source is not LocalObjectStore || !source.Exists(NativeOwnerLock))
        {
            return null;
        }
        string path = Path.Combine(source.Location, NativeOwnerLock);
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)
            || File.GetAttributes(Path.GetDirectoryName(path)!).HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidDataException("A linked native archive lock requires manual review.");
        }
        FileStream handle = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (handle.Length == 0)
        {
            return handle;
        }
        handle.Dispose();
        throw new InvalidDataException("A native archive ownership file with content requires manual review.");
    }

    private static async Task ImportAsync<TRow>(ArchiveJournal journal, string prefix, List<JsonObject> source,
        Func<TRow, long> timestamp, Func<TRow, TRow> replay, string id, string hash, CancellationToken ct) where TRow : class, new()
    {
        if (source.Count == 0) { throw new InvalidDataException("Empty legacy segment requires explicit review."); }
        string[] fields = typeof(TRow).GetProperties().Select(p => p.Name).ToArray();
        List<TRow> rows = new(source.Count);
        foreach (JsonObject item in source)
        {
            ct.ThrowIfCancellationRequested();
            if (typeof(TRow) == typeof(MarketArchive.StoredDeltaRow))
            {
                item.TryAdd(nameof(MarketArchive.StoredDeltaRow.UnsignedHighBits), 0);
            }
            foreach (string field in fields)
            {
                if (item[field] is null)
                {
                    throw new InvalidDataException($"Missing {typeof(TRow).Name} column {field}.");
                }
            }

            try
            {
                TRow row = item.Deserialize<TRow>(ArchiveJournal.Json) ?? throw new JsonException("Null source row.");
                if (row is MarketArchive.TradeRow t && (!Enum.IsDefined((AggressorSide)t.Aggressor) || string.IsNullOrWhiteSpace(t.TradeId))
                    || !Matches(row, replay(row)))
                {
                    throw new InvalidDataException($"Invalid or lossy {typeof(TRow).Name} at row {rows.Count + 1}.");
                }
                rows.Add(row);
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or JsonException)
            {
                throw new InvalidDataException($"Unreadable {typeof(TRow).Name} at row {rows.Count + 1}.", ex);
            }
        }

        // Check earlier conversions against their source as well. A valid hash
        // on the staged bytes alone cannot prove which input produced them.
        ArchiveCommit? prior = journal.Commits(prefix).FirstOrDefault(c => c.Id == id).Commit;
        if (prior is not null && (prior.SourceHash != hash || prior.Replaces.Length != 0
            || prior.Segments.Sum(s => (long)s.Rows) != rows.Count))
        {
            throw new InvalidDataException("Checkpoint does not match the legacy source.");
        }

        List<ArchiveSegment> segments = [];
        var sorted = rows.OrderBy(timestamp).ToList();
        for (int offset = 0; offset < sorted.Count;)
        {
            int length = MarketArchive.SegmentLength(sorted, offset, timestamp, MarketArchive.MaxRowsPerFile);
            TRow[] chunk = [.. sorted.GetRange(offset, length)];
            offset += length;
            long start = timestamp(chunk[0]);
            long end = timestamp(chunk[^1]);
            ArchiveSegment segment;
            if (prior is null)
            {
                segment = await journal.StageAsync(prefix, start, end, chunk.Length, segments.Count,
                    stream => ParquetSerializer.SerializeAsync(chunk, stream, cancellationToken: ct), ct).ConfigureAwait(false);
            }
            else
            {
                segment = prior.Segments[segments.Count];
                if (segment.Start != start || segment.End != end || segment.Rows != chunk.Length)
                {
                    throw new InvalidDataException("Checkpoint bounds do not match the legacy source.");
                }
            }
            await using Stream verify = await journal.OpenVerifiedAsync(segment, ct).ConfigureAwait(false);
            var restored = await ParquetSerializer.DeserializeAsync<TRow>(verify, cancellationToken: ct).ConfigureAwait(false);
            TRow[] verified = [.. restored.Data];
            if (verified.Length != chunk.Length || !chunk.Zip(verified, Matches).All(matches => matches))
            {
                throw new InvalidDataException("Converted rows differ from source rows; no manifest committed.");
            }
            segments.Add(segment);
        }
        if (prior is null)
        {
            await journal.PublishAsync(prefix, segments, [], ct, id, hash).ConfigureAwait(false);
        }

        static bool Matches(TRow a, TRow b) => JsonNode.DeepEquals(JsonSerializer.SerializeToNode(a), JsonSerializer.SerializeToNode(b));
    }

    private static MarketKey Market(string value) => value.StartsWith("bx-market:", StringComparison.Ordinal) ? MarketKey.Parse(value) : LegacyIdentityReader.ReadMarket(value);

    private static CandleSeries Candle(string value) => value.StartsWith("bx-candle:", StringComparison.Ordinal) ? CandleSeries.Parse(value) : LegacyIdentityReader.ReadCandle(value);

    private static string DecodeLegacyName(string value) => value.StartsWith("bx-", StringComparison.Ordinal)
        ? Bytex.Core.Serialization.ObjectKeyCodec.Decode(value) : value.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase).Replace("%5C", "\\", StringComparison.OrdinalIgnoreCase).Replace("%3A", ":", StringComparison.OrdinalIgnoreCase).Replace("%25", "%", StringComparison.OrdinalIgnoreCase);

    private static void Rename(JsonObject obj, string oldName, string newName)
    {
        string[] matches = obj.Select(p => p.Key)
            .Where(k => k.Equals(oldName, StringComparison.OrdinalIgnoreCase)
                || k.Equals(newName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0) { return; }
        if (matches.Length > 1) { throw new InvalidDataException($"Ambiguous field: {newName}"); }
        if (matches[0] == newName) { return; }

        JsonNode? value = obj[matches[0]];
        obj.Remove(matches[0]);
        obj[newName] = value;
    }

    internal static Task AtomicTextAsync(IObjectStore store, string key, string text, CancellationToken ct) =>
        store.WriteAsync(key, stream => stream.WriteAsync(Encoding.UTF8.GetBytes(text), ct).AsTask(), ct);
}
