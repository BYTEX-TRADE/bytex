using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Data;

/// <summary>
/// Column mapping for CSV files. Names are matched case-insensitively against the header row.
/// </summary>
public sealed record CsvColumns
{
    public string Timestamp { get; init; } = "timestamp";

    public string Open { get; init; } = "open";

    public string High { get; init; } = "high";

    public string Low { get; init; } = "low";

    public string Close { get; init; } = "close";

    public string Volume { get; init; } = "volume";

    public string Bid { get; init; } = "bid";

    public string Ask { get; init; } = "ask";

    public string BidSize { get; init; } = "bid_size";

    public string AskSize { get; init; } = "ask_size";

    public string Price { get; init; } = "price";

    public string Size { get; init; } = "size";

    public string Side { get; init; } = "side";

    public string TradeId { get; init; } = "trade_id";

    public char Separator { get; init; } = ',';

    /// <summary>Timestamp format: "iso", "unix_s", "unix_ms", "unix_us", "unix_ns", or a .NET format string.</summary>
    public string TimestampFormat { get; init; } = "iso";

    /// <summary>
    /// False for a file whose first line is already data, which is most of what an exchange hands out of its own
    /// archive. Columns are then addressed by position - <c>Timestamp = "0"</c>, <c>Open = "1"</c> - because a file
    /// with no header has no names to match, and inventing some would only move the guess.
    /// </summary>
    public bool HasHeader { get; init; } = true;
}

/// <summary>
/// Reads bars, quotes, and trades from CSV files using an instrument for precision.
/// </summary>
public static class CsvLoader
{
    public static IReadOnlyList<Bar> LoadBars(string path, Instrument instrument, CandleSeries candleSeries, CsvColumns? columns = null)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        columns ??= new CsvColumns();
        List<Bar> bars = new();
        string[] mappedOptional = ExplicitOptional((columns.Volume, Defaults.Volume));
        foreach (Dictionary<string, string> row in ReadRows(path, columns.Separator, columns.HasHeader, mappedOptional))
        {
            UnixNanos ts = ParseTimestamp(Get(row, columns.Timestamp), columns.TimestampFormat);
            Price open = instrument.MakePrice(Dec(Get(row, columns.Open)));
            Price high = instrument.MakePrice(Dec(Get(row, columns.High)));
            Price low = instrument.MakePrice(Dec(Get(row, columns.Low)));
            Price close = instrument.MakePrice(Dec(Get(row, columns.Close)));
            Quantity volume = new(Dec(GetOptional(row, columns.Volume) ?? "0"), instrument.SizePrecision);
            bars.Add(new Bar(candleSeries, open, high, low, close, volume, ts, ts));
        }

        // Stable, so rows sharing a timestamp leave the loader in the order the file had them.
        return bars.OrderBy(b => b.CreatedTime).ToList();
    }

    public static IReadOnlyList<QuoteTick> LoadQuoteTicks(string path, Instrument instrument, CsvColumns? columns = null)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        columns ??= new CsvColumns();
        List<QuoteTick> ticks = new();
        string[] mappedOptional = ExplicitOptional((columns.BidSize, Defaults.BidSize), (columns.AskSize, Defaults.AskSize));
        foreach (Dictionary<string, string> row in ReadRows(path, columns.Separator, columns.HasHeader, mappedOptional))
        {
            UnixNanos ts = ParseTimestamp(Get(row, columns.Timestamp), columns.TimestampFormat);
            Price bid = instrument.MakePrice(Dec(Get(row, columns.Bid)));
            Price ask = instrument.MakePrice(Dec(Get(row, columns.Ask)));
            Quantity bidSize = new(Dec(GetOptional(row, columns.BidSize) ?? "1"), instrument.SizePrecision);
            Quantity askSize = new(Dec(GetOptional(row, columns.AskSize) ?? "1"), instrument.SizePrecision);
            ticks.Add(new QuoteTick(instrument.Id, bid, ask, bidSize, askSize, ts, ts));
        }

        return ticks.OrderBy(t => t.CreatedTime).ToList();
    }

    public static IReadOnlyList<TradeTick> LoadTradeTicks(string path, Instrument instrument, CsvColumns? columns = null)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        columns ??= new CsvColumns();
        List<TradeTick> ticks = new();
        HashSet<string> supplied = new(StringComparer.Ordinal);
        List<int> missing = new();
        string[] mappedOptional = ExplicitOptional((columns.Side, Defaults.Side), (columns.TradeId, Defaults.TradeId));
        foreach (Dictionary<string, string> row in ReadRows(path, columns.Separator, columns.HasHeader, mappedOptional))
        {
            UnixNanos ts = ParseTimestamp(Get(row, columns.Timestamp), columns.TimestampFormat);
            Price price = instrument.MakePrice(Dec(Get(row, columns.Price)));
            Quantity size = new(Dec(Get(row, columns.Size)), instrument.SizePrecision);
            AggressorSide aggressor = ParseSide(GetOptional(row, columns.Side));
            string? id = GetOptional(row, columns.TradeId);
            if (id is null)
            {
                missing.Add(ticks.Count);
            }
            else
            {
                supplied.Add(id);
            }

            ticks.Add(new TradeTick(instrument.Id, price, size, aggressor, id is null ? default : new TradeId(id), ts, ts));
        }

        // A later row may already own the next number. Assign IDs in input
        // order after reserving every explicit identifier, then sort by time.
        long counter = 0;
        foreach (int i in missing)
        {
            string id;
            do
            {
                id = (++counter).ToString(CultureInfo.InvariantCulture);
            }
            while (supplied.Contains(id));

            ticks[i] = ticks[i] with { TradeId = new TradeId(id) };
        }

        return ticks.OrderBy(t => t.CreatedTime).ToList();
    }

    private static IEnumerable<Dictionary<string, string>> ReadRows(string path, char separator, bool hasHeader = true, IReadOnlyList<string>? requiredOptional = null)
    {
        using StreamReader reader = new(path);
        string[]? names = null;
        string?[]? positions = null;

        if (hasHeader)
        {
            names = ReadRecord(reader, separator);
            if (names is null)
            {
                yield break;
            }

            HashSet<string> headers = new(StringComparer.OrdinalIgnoreCase);
            foreach (string name in names)
            {
                if (!headers.Add(name))
                {
                    throw new FormatException($"Duplicate CSV column '{name}'.");
                }
            }

            // Preserve a literal numeric header, including in a ragged row where
            // that named field is absent. Otherwise zero-based positions are aliases.
            positions = [.. Enumerable.Range(0, names.Length)
                .Select(i => i.ToString(CultureInfo.InvariantCulture))
                .Select(index => headers.Contains(index) ? null : index)];

            if (requiredOptional is { Count: > 0 })
            {
                HashSet<string> available = new(headers, StringComparer.OrdinalIgnoreCase);
                foreach (string? position in positions)
                {
                    if (position is not null)
                    {
                        available.Add(position);
                    }
                }

                foreach (string column in requiredOptional)
                {
                    if (!available.Contains(column))
                    {
                        throw new FormatException($"CSV is missing column '{column}'.");
                    }
                }
            }
        }

        HashSet<string>? unseenOptional = !hasHeader && requiredOptional is { Count: > 0 }
            ? new HashSet<string>(requiredOptional, StringComparer.OrdinalIgnoreCase)
            : null;
        bool anyRow = false;

        while (ReadRecord(reader, separator) is { } values)
        {
            if (values is [""])
            {
                continue;
            }

            anyRow = true;

            // With no header the columns are their own positions, so a caller names them "0", "1" and so on. The
            // names are built per row rather than once, because a headerless file may have ragged rows and a column
            // that is not there must be absent rather than holding a previous row's value.
            string[] keys = names ?? [.. Enumerable.Range(0, values.Length).Select(i => i.ToString(CultureInfo.InvariantCulture))];

            Dictionary<string, string> row = new(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < keys.Length && i < values.Length; i++)
            {
                row[keys[i]] = values[i];
                if (positions?[i] is { } position)
                {
                    row[position] = values[i];
                }
            }

            if (unseenOptional is { Count: > 0 })
            {
                unseenOptional.RemoveWhere(row.ContainsKey);
            }

            yield return row;
        }

        if (anyRow && unseenOptional is { Count: > 0 })
        {
            string missing = requiredOptional!.First(unseenOptional.Contains);
            throw new FormatException($"CSV is missing column '{missing}'.");
        }
    }

    // A quoted field can span physical lines. Treat CR/LF as record separators
    // only outside quotes, preserving embedded line endings and doubled quotes.
    private static string[]? ReadRecord(TextReader reader, char separator)
    {
        if (reader.Peek() < 0)
        {
            return null;
        }

        List<string> fields = new();
        System.Text.StringBuilder current = new();
        bool quoted = false;
        bool closed = false;
        while (true)
        {
            int value = reader.Read();
            if (value < 0)
            {
                if (quoted)
                {
                    throw new FormatException("Unterminated quoted CSV field.");
                }

                break;
            }

            char c = (char)value;
            if (quoted)
            {
                if (c != '"')
                {
                    current.Append(c);
                }
                else if (reader.Peek() == '"')
                {
                    reader.Read();
                    current.Append('"');
                }
                else
                {
                    quoted = false;
                    closed = true;
                }
            }
            else if (c == separator)
            {
                fields.Add(current.ToString().Trim());
                current.Clear();
                closed = false;
            }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && reader.Peek() == '\n')
                {
                    reader.Read();
                }

                break;
            }
            else if (closed)
            {
                if (!char.IsWhiteSpace(c))
                {
                    throw new FormatException("Unexpected characters after a quoted CSV field.");
                }
            }
            else if (c == '"')
            {
                if (current.Length != 0)
                {
                    throw new FormatException("Unexpected quote inside an unquoted CSV field.");
                }

                quoted = true;
            }
            else if (current.Length != 0 || !char.IsWhiteSpace(c))
            {
                current.Append(c);
            }
        }

        fields.Add(current.ToString().Trim());
        return [.. fields];
    }

    private static string Get(Dictionary<string, string> row, string column) =>
        row.TryGetValue(column, out string? value) ? value : throw new FormatException($"CSV is missing column '{column}'.");

    private static readonly CsvColumns Defaults = new();

    private static string[] ExplicitOptional(params (string Column, string Default)[] optional) =>
        [.. optional.Where(o => !string.Equals(o.Column, o.Default, StringComparison.OrdinalIgnoreCase)).Select(o => o.Column)];

    private static string? GetOptional(Dictionary<string, string> row, string column)
    {
        string? value = row.GetValueOrDefault(column);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static decimal Dec(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static AggressorSide ParseSide(string? text) => text?.Trim().ToUpperInvariant() switch
    {
        "BUY" or "BUYER" or "B" or "1" => AggressorSide.Buyer,
        "SELL" or "SELLER" or "S" or "2" => AggressorSide.Seller,
        _ => AggressorSide.None,
    };

    public static UnixNanos ParseTimestamp(string text, string format)
    {
        switch (format)
        {
            case "iso":
                if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                {
                    throw new FormatException("A numeric epoch requires an explicit Unix timestamp unit.");
                }

                // Preserve sub-tick digits for either ISO fractional separator.
                return UnixNanos.Parse(text.Replace(',', '.'));
            case "unix_s":
                return UnixNanos.FromSeconds(long.Parse(text, CultureInfo.InvariantCulture));
            case "unix_ms":
                return UnixNanos.FromMilliseconds(long.Parse(text, CultureInfo.InvariantCulture));
            case "unix_us":
                return UnixNanos.FromMicroseconds(long.Parse(text, CultureInfo.InvariantCulture));
            case "unix_ns":
                return new UnixNanos(long.Parse(text, CultureInfo.InvariantCulture));
            default:
                DateTime parsed = DateTime.ParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                return UnixNanos.FromDateTime(parsed);
        }
    }
}
