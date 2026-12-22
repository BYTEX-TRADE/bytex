using System.Globalization;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Babyhex7.BookPressure.Prep;

/// <summary>
/// Reads rows of the Tardis <c>book_snapshot_25</c> CSV and keeps the last snapshot of every sampling interval.
///
/// <para>
/// A row is <c>exchange,symbol,timestamp,local_timestamp</c> followed by four columns per level:
/// <c>asks[i].price,asks[i].amount,bids[i].price,bids[i].amount</c>. Timestamps are microseconds since the epoch.
/// An empty price or amount ends that side's ladder.
/// </para>
///
/// <para>
/// Sampling is deterministic: the snapshot kept for interval <c>k</c> is the last row whose exchange timestamp falls in
/// <c>[k * interval, (k + 1) * interval)</c>, and it keeps its own timestamp. Nothing is interpolated or invented.
/// </para>
/// </summary>
public sealed class SnapshotSampler
{
    private const int FixedColumns = 4;
    private const int ColumnsPerLevel = 4;

    private readonly MarketKey _market;
    private readonly long _intervalMicros;
    private readonly byte _pricePrecision;
    private readonly byte _sizePrecision;
    private string[]? _pending;
    private long _pendingBucket = long.MinValue;
    private ulong _sequence;

    public SnapshotSampler(MarketKey market, TimeSpan interval, byte pricePrecision, byte sizePrecision)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        _market = market;
        _intervalMicros = interval.Ticks / 10;
        _pricePrecision = pricePrecision;
        _sizePrecision = sizePrecision;
    }

    /// <summary>Rows read so far, header excluded.</summary>
    public long RowsRead { get; private set; }

    /// <summary>
    /// Feeds one data row. Returns the finished snapshot of the previous interval when this row opens a new one.
    /// </summary>
    public OrderBookDepth? Add(string[] row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Length < FixedColumns + ColumnsPerLevel)
        {
            return null;
        }

        RowsRead++;
        long ts = long.Parse(row[2], CultureInfo.InvariantCulture);
        long bucket = ts / _intervalMicros;
        OrderBookDepth? finished = null;
        if (_pending is not null && bucket != _pendingBucket)
        {
            if (bucket < _pendingBucket)
            {
                throw new InvalidDataException($"Row at {ts} us is earlier than the interval already open; the file is not in time order.");
            }

            finished = Build(_pending);
        }

        _pending = row;
        _pendingBucket = bucket;
        return finished;
    }

    /// <summary>The snapshot of the last open interval, once the input has ended.</summary>
    public OrderBookDepth? Flush()
    {
        OrderBookDepth? last = _pending is null ? null : Build(_pending);
        _pending = null;
        return last;
    }

    private OrderBookDepth? Build(string[] row)
    {
        List<BookLevel> asks = Ladder(row, offset: 0);
        List<BookLevel> bids = Ladder(row, offset: 2);
        if (asks.Count == 0 && bids.Count == 0)
        {
            return null;
        }

        UnixNanos ts = UnixNanos.FromMicroseconds(long.Parse(row[2], CultureInfo.InvariantCulture));
        UnixNanos local = UnixNanos.FromMicroseconds(long.Parse(row[3], CultureInfo.InvariantCulture));
        _sequence++;
        return new OrderBookDepth(_market, bids, asks, RecordFlags.Snapshot, _sequence, ts, local);
    }

    private List<BookLevel> Ladder(string[] row, int offset)
    {
        List<BookLevel> levels = [];
        for (int column = FixedColumns + offset; column + 1 < row.Length; column += ColumnsPerLevel)
        {
            string price = row[column];
            string amount = row[column + 1];
            if (price.Length == 0 || amount.Length == 0)
            {
                break;
            }

            decimal size = decimal.Parse(amount, NumberStyles.Float, CultureInfo.InvariantCulture);
            if (size <= 0m)
            {
                break;
            }

            levels.Add(new BookLevel(
                new Price(decimal.Parse(price, NumberStyles.Float, CultureInfo.InvariantCulture), _pricePrecision),
                new Quantity(size, _sizePrecision)));
        }

        return levels;
    }
}
