using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using Bytex.Core.Migration;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Bytex.Cli;

internal static class SnapshotCommands
{
    internal static void AddTo(Command catalog, Option<string> path)
    {
        Option<string> revision = new("--revision") { Required = true };
        Option<bool> legacy = new("--legacy-keys") { Description = "Map identities to the legacy catalog vocabulary." };
        Command coverage = new("coverage", "Read committed ranges from a verified archive revision.");
        coverage.Options.Add(path);
        coverage.Options.Add(revision);
        coverage.Options.Add(legacy);
        coverage.SetAction(result =>
        {
            MarketArchive archive = Open(result.GetValue(path)!, result.GetValue(revision)!);
            bool originalKeys = result.GetValue(legacy);
            var rows = archive.Entries().Select(entry => new
            {
                entry.Kind,
                key = originalKeys ? LegacyKey(entry) : entry.Key,
                nativeKey = entry.Key,
                start = entry.Start?.ToDateTimeOffset(),
                end = entry.End?.ToDateTimeOffset(),
                entry.FileCount,
                entry.SizeBytes,
                spans = Spans(archive, entry),
            });
            Console.WriteLine(JsonSerializer.Serialize(rows, JsonSerializerOptions.Web));
            return 0;
        });
        catalog.Subcommands.Add(coverage);

        Option<string> series = new("--series") { Required = true };
        Option<string?> start = new("--start");
        Option<string?> end = new("--end");
        Option<int> limit = new("--limit") { DefaultValueFactory = _ => 1500 };
        Option<bool> summary = new("--summary");
        Option<string?> output = new("--output");
        Command bars = new("bars", "Read candles from a verified archive revision.");
        foreach (Option option in new Option[] { path, revision, legacy, series, start, end, limit, summary, output })
        {
            bars.Options.Add(option);
        }
        bars.SetAction(async (result, ct) =>
        {
            MarketArchive archive = Open(result.GetValue(path)!, result.GetValue(revision)!);
            string key = result.GetValue(series)!;
            var candle = result.GetValue(legacy) ? LegacyIdentityReader.ReadCandle(key) : CandleSeries.Parse(key);
            int size = result.GetValue(limit);
            if (size is < 1 or > 2_000_000)
            {
                Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"--limit must be between 1 and {2_000_000}, got {size}."));
                return 1;
            }

            bool stats = result.GetValue(summary);
            string? startText = result.GetValue(start);
            if (!TryParseTime(startText, out UnixNanos? from))
            {
                Console.Error.WriteLine($"Invalid --start timestamp '{startText}'.");
                return 1;
            }

            string? endText = result.GetValue(end);
            if (!TryParseTime(endText, out UnixNanos? to))
            {
                Console.Error.WriteLine($"Invalid --end timestamp '{endText}'.");
                return 1;
            }
            if (from?.Value > to?.Value) { throw new ArgumentException("Invalid period."); }
            bool earliest = from.HasValue && !to.HasValue;
            Queue<Candle> rows = new();
            long count = 0;
            long? firstCreatedTime = null, lastCreatedTime = null;
            Candle? first = null, last = null;
            await foreach (var b in archive.StreamBarsAsync(candle, from, to, ct))
            {
                if (b.IsRevision) { continue; }
                var value = new Candle(b.EventTime.ToDateTimeOffset(), b.Open.Value, b.High.Value, b.Low.Value, b.Close.Value, b.Volume.Value);
                if (stats)
                {
                    firstCreatedTime ??= b.CreatedTime.Value;
                    lastCreatedTime = b.CreatedTime.Value;
                    first ??= value;
                    last = value;
                    count++;
                    continue;
                }
                if (rows.Count == size) { rows.Dequeue(); }
                rows.Enqueue(value);
                if (earliest && rows.Count == size) { break; }
            }
            object data = stats ? new { count, first, last, firstCreatedTime, lastCreatedTime } : rows;
            if (result.GetValue(output) is { } filename)
            {
                await using var target = new FileStream(filename, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await JsonSerializer.SerializeAsync(target, data, JsonSerializerOptions.Web, ct);
            }
            else
            {
                Console.WriteLine(JsonSerializer.Serialize(data, JsonSerializerOptions.Web));
            }
            return 0;
        });
        catalog.Subcommands.Add(bars);
    }

    private sealed record Candle(DateTimeOffset At, decimal Open, decimal High, decimal Low, decimal Close, decimal Volume);
    private sealed record Span(DateTimeOffset Start, DateTimeOffset End);

    private static bool TryParseTime(string? text, out UnixNanos? value)
    {
        if (text is null)
        {
            value = null;
            return true;
        }

        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed))
        {
            value = null;
            return false;
        }

        value = UnixNanos.FromDateTimeOffset(parsed);
        return true;
    }

    private static MarketArchive Open(string path, string revision)
    {
        if (!Directory.Exists(path)) { throw new DirectoryNotFoundException(path); }
        MarketArchive archive = new(path);
        if (!string.Equals(revision, archive.SnapshotRevision, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The selected revision does not match the archive snapshot.");
        }
        return archive;
    }

    private static IEnumerable<Span> Spans(MarketArchive archive, CatalogEntry entry)
    {
        long tolerance = 0;
        if (entry.Kind == "bars" && CandleSeries.Parse(entry.Key).Spec is { IsTimeAggregated: true } spec)
        {
            tolerance = spec.IntervalNanos;
        }
        long? first = null;
        long last = 0;
        foreach (var segment in archive.Segments(entry.Kind, entry.Key).OrderBy(s => s.Start))
        {
            if (first.HasValue && (decimal)segment.Start - last > tolerance)
            {
                yield return new(new UnixNanos(first.Value).ToDateTimeOffset(), new UnixNanos(last).ToDateTimeOffset());
                first = null;
            }
            last = first.HasValue ? Math.Max(last, segment.End) : segment.End;
            first ??= segment.Start;
        }
        if (first.HasValue) { yield return new(new UnixNanos(first.Value).ToDateTimeOffset(), new UnixNanos(last).ToDateTimeOffset()); }
    }

    private static string LegacyKey(CatalogEntry entry)
    {
        if (entry.Kind != "bars") { return MarketId(MarketKey.Parse(entry.Key)); }
        var candle = CandleSeries.Parse(entry.Key);
        string origin = candle.IsProvider ? "EXTERNAL" : "INTERNAL";
        string text = string.Create(CultureInfo.InvariantCulture,
            $"{MarketId(candle.MarketKey)}-{candle.Spec.Step}-{candle.Spec.Aggregation.ToString().ToUpperInvariant()}-{candle.Spec.PriceType.ToString().ToUpperInvariant()}-{origin}");
        if (LegacyIdentityReader.ReadCandle(text) != candle) { throw new InvalidDataException("Candle identity cannot be represented by a legacy key."); }
        return text;
    }

    private static string MarketId(MarketKey market)
    {
        string text = $"{market.Symbol.Value}.{market.Venue.Value}";
        if (LegacyIdentityReader.ReadMarket(text) != market) { throw new InvalidDataException("Market identity cannot be represented by a legacy key."); }
        return text;
    }
}
