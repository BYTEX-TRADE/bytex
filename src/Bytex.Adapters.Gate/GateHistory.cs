using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Gate;

/// <summary>
/// Gate's candle and funding history, read the way a running node sees it. The data clients answer
/// <c>RequestBars</c> and <c>RequestFundingRates</c> with this, and anything that stores history - a catalog
/// download, which has no node at all - calls the same methods, so stored bars and live bars never disagree about
/// what an interval looked like.
/// <para>
/// Everything here is public and static on purpose: a host that stores history has no node and no client to borrow a
/// private method from, and a private one on the data client is how paging comes to be written twice.
/// </para>
/// </summary>
public static class GateHistory
{
    // Gate returns the newest trades first and excludes the upper second. Ask for the
    // whole outer seconds, then apply inclusive nanosecond bounds to the decoded rows.
    internal static async Task<IReadOnlyList<IData>> TradesAsync(
        GateHttp http, string path, string symbol, RequestTradeTicks request,
        Func<JsonElement, TradeTick?> decode, CancellationToken ct)
    {
        const int pageSize = 1000;
        List<TradeTick> trades = [];
        Stack<(long? Start, long? End)> windows = new();
        windows.Push((request.Start?.Value / UnixNanos.NanosPerSecond, (request.End?.Value / UnixNanos.NanosPerSecond) + 1));
        while (windows.TryPop(out var window) && (request.Limit is null || trades.Count < request.Limit))
        {
            Dictionary<string, string> query = new(StringComparer.Ordinal)
            {
                [path == "/spot/trades" ? "currency_pair" : "contract"] = symbol,
                ["limit"] = pageSize.ToString(CultureInfo.InvariantCulture),
            };
            if (window.Start is { } start)
            {
                query["from"] = start.ToString(CultureInfo.InvariantCulture);
            }

            if (window.End is { } end)
            {
                query["to"] = end.ToString(CultureInfo.InvariantCulture);
            }

            JsonElement page = await http.GetPublicAsync(path, query, ct).ConfigureAwait(false);
            if (page.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("Gate trade history did not contain an array.");
            }

            bool saturated = page.GetArrayLength() == pageSize && window.Start.HasValue && window.End.HasValue;
            if (saturated && window.Start is { } first && window.End is { } stop && stop - first > 1)
            {
                // There is no sub-second cursor. Split without overlapping and visit the newest half first.
                long middle = first + ((stop - first) / 2);
                if (request.Start.HasValue)
                {
                    windows.Push((middle, stop));
                    windows.Push((first, middle));
                }
                else
                {
                    windows.Push((first, middle));
                    windows.Push((middle, stop));
                }
                continue;
            }

            foreach (JsonElement row in page.EnumerateArray())
            {
                if (decode(row) is not { } trade) { continue; }
                if ((request.Start is null || trade.EventTime >= request.Start) &&
                    (request.End is null || trade.EventTime <= request.End))
                {
                    trades.Add(trade);
                }
            }

            if (saturated && (request.Limit is null || request.Limit > trades.Count))
            {
                throw new InvalidDataException("Gate trade history saturated a single second.");
            }
        }

        // Preserve the venue's sequence within equal timestamps when returning oldest first.
        trades.Reverse();
        var ordered = trades.OrderBy(t => t.EventTime.Value);
        int limit = request.Limit ?? trades.Count;
        return [.. (request.Start.HasValue ? ordered.Take(limit) : ordered.TakeLast(limit)).Cast<IData>()];
    }

    /// <summary>
    /// Closed bars between <paramref name="start"/> and <paramref name="end"/>, oldest first: every bar that closes
    /// at or after <paramref name="start"/> and opens at or before <paramref name="end"/>, never the candle that is
    /// still forming.
    /// </summary>
    public static Task<IReadOnlyList<Bar>> FetchBarsAsync(GateHttp http, Instrument instrument, CandleSeries candleSeries, DateTimeOffset start, DateTimeOffset end, CancellationToken ct = default) =>
        FetchBarsAsync(
            http,
            instrument,
            candleSeries,
            UnixNanos.FromDateTimeOffset(start),
            UnixNanos.FromDateTimeOffset(end),
            null,
            UnixNanos.FromDateTimeOffset(DateTimeOffset.UtcNow),
            ct);

    /// <summary>
    /// Closed bars, oldest first, the newest <paramref name="limit"/> of them when a limit is given. As in the other
    /// adapters, <paramref name="end"/> bounds a candle's open time and <paramref name="start"/> its close time.
    /// <para>
    /// Three things about this venue's candles are handled here and are invisible above it, and all three are silent
    /// when got wrong rather than loud.
    /// </para>
    /// <para>
    /// The timestamps are in SECONDS - the row's own stamp, and the <c>from</c> and <c>to</c> the request carries.
    /// Sending milliseconds is refused outright with a range error, which is the one mercy here; READING a stamp as
    /// milliseconds is not refused by anything and places a 2026 bar in 1970.
    /// </para>
    /// <para>
    /// A stamp is the candle's OPEN, and a bar in this engine is stamped at its CLOSE, so one interval is added to
    /// every row. The last row the venue returns is the candle still forming, which <see cref="BarWindow.Closed"/>
    /// removes.
    /// </para>
    /// <para>
    /// The row's SHAPE differs between the venue's own markets. Spot answers an array of strings ordered
    /// [open time, quote volume, CLOSE, HIGH, LOW, OPEN, base volume, window closed]; the two derivative markets
    /// answer objects with named fields, sizes counted in contracts, and no window-closed flag at all. Reading one
    /// with the other's layout would give four real prices in the wrong slots with no error anywhere.
    /// </para>
    /// <para>
    /// The venue does write a candle for an interval nothing traded in - a flat one at the previous close with zero
    /// volume - which is measured rather than assumed: BVOL_USDT answered 61 consecutive minutes with every row at
    /// zero volume and no gap between any two. So nothing is filled in here, unlike on KuCoin.
    /// </para>
    /// </summary>
    public static async Task<IReadOnlyList<Bar>> FetchBarsAsync(GateHttp http, Instrument instrument, CandleSeries candleSeries, UnixNanos? start, UnixNanos? end, int? limit, UnixNanos now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(instrument);

        if (instrument.Id != candleSeries.MarketKey)
        {
            throw new ArgumentException("The instrument must match the requested Gate candle series.", nameof(instrument));
        }

        if (candleSeries.Spec.PriceType != PriceType.Last)
        {
            throw new ArgumentException("Gate candlesticks use the last trade price.", nameof(candleSeries));
        }

        long interval = candleSeries.Spec.IsTimeAggregated ? candleSeries.Spec.IntervalNanos : 0;
        if (interval <= 0)
        {
            throw new ArgumentException($"Bar type {candleSeries} is not time-aggregated; Gate history has time bars only.", nameof(candleSeries));
        }

        bool spot = http.ProductType == GateProductType.Spot;
        int page = spot ? GateVenue.SpotCandlePage : GateFuturesVenue.CandlePage;
        int span = spot ? GateVenue.SpotCandleSpan : GateFuturesVenue.CandleSpan;
        int take = BarWindow.Wanted(limit, start, page);

        long intervalSeconds = interval / UnixNanos.NanosPerSecond;
        long lastOpen = Math.Min((end ?? now).Value, now.Value);
        long lastOpenSeconds = lastOpen / UnixNanos.NanosPerSecond;

        // Include the interval covering the end, which may still be forming.
        long back = (long)Math.Min(lastOpenSeconds, (take + 1m) * intervalSeconds);
        long cursor = start is { } from
            ? Math.Max(0, (from.Value / UnixNanos.NanosPerSecond) - intervalSeconds)
            : Math.Max(0, lastOpenSeconds - back);

        List<Bar> bars = new();
        while (cursor <= lastOpenSeconds)
        {
            // Derivative responses can truncate the last candle at the request's upper bound.
            // Leave room inside the venue cap to request the full interval for that final open.
            long windowEnd = Math.Min(lastOpenSeconds, cursor + ((spot ? span : span - 1) * intervalSeconds));
            long through = spot ? windowEnd : Math.Min(now.Value / UnixNanos.NanosPerSecond, windowEnd + intervalSeconds);
            JsonElement data = await CandlesAsync(http, candleSeries, cursor, through, ct).ConfigureAwait(false);
            foreach (JsonElement row in data.EnumerateArray())
            {
                long openSeconds = spot ? row[0].LongValue() : row.Long("t");
                UnixNanos close = new((openSeconds * UnixNanos.NanosPerSecond) + interval);
                if (openSeconds < cursor || openSeconds > windowEnd
                    || (spot && row.GetArrayLength() > 7 && string.Equals(row[7].ToString(), "false", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                Bar bar = spot ? SpotBar(row, candleSeries, instrument, close) : DerivativeBar(row, candleSeries, instrument, close);
                if (GateCandle.ValidRange(bar.Open.Value, bar.High.Value, bar.Low.Value, bar.Close.Value)) { bars.Add(bar); }
            }

            // The walk is forward. An empty window can precede listing or a trading halt.
            cursor = windowEnd + 1;
        }

        IReadOnlyList<Bar> window = BarWindow.Closed(bars, candleSeries, start, end, now);
        return BarWindow.Capped(window, start, take);
    }

    /// <summary>
    /// One window of candles. The window is bounded here rather than at the venue because the two derivative
    /// markets disagree about what a too-wide one deserves: delivery refuses it and perpetual futures answers with
    /// the newest rows of it and says nothing about the ones it dropped.
    /// </summary>
    private static Task<JsonElement> CandlesAsync(GateHttp http, CandleSeries candleSeries, long fromSeconds, long toSeconds, CancellationToken ct)
    {
        string raw = GateVenue.ToRawSymbol(candleSeries.MarketKey);
        Dictionary<string, string> query = new(StringComparer.Ordinal)
        {
            [http.ProductType == GateProductType.Spot ? "currency_pair" : "contract"] = raw,
            ["interval"] = GateVenue.Interval(candleSeries.Spec),
            ["from"] = fromSeconds.ToString(CultureInfo.InvariantCulture),
            ["to"] = toSeconds.ToString(CultureInfo.InvariantCulture),
        };

        string path = http.ProductType == GateProductType.Spot
            ? "/spot/candlesticks"
            : GateFuturesVenue.Prefix(http.ProductType) + "/candlesticks";

        return http.GetPublicAsync(path, query, ct);
    }

    /// <summary>
    /// A spot row as a bar. The order is [open time, quote volume, close, high, low, open, base volume, window
    /// closed] - close before high, and the OPEN last, which is the reverse of where every other venue in this
    /// repository puts it. The volume taken is the base one, so a bar off this venue measures the same thing as a bar
    /// off any other.
    /// </summary>
    private static Bar SpotBar(JsonElement row, CandleSeries candleSeries, Instrument instrument, UnixNanos close) =>
        new(candleSeries,
            instrument.MakePrice(row[5].DecValue()),
            instrument.MakePrice(row[3].DecValue()),
            instrument.MakePrice(row[4].DecValue()),
            instrument.MakePrice(row[2].DecValue()),
            instrument.MakeQuantity(row[6].DecValue()),
            close,
            close);

    /// <summary>
    /// A derivative row as a bar. The fields are named, so nothing depends on their order; the volume the venue
    /// reports is a number of CONTRACTS and becomes base currency here.
    /// </summary>
    private static Bar DerivativeBar(JsonElement row, CandleSeries candleSeries, Instrument instrument, UnixNanos close) =>
        new(candleSeries,
            instrument.MakePrice(row.Dec("o")),
            instrument.MakePrice(row.Dec("h")),
            instrument.MakePrice(row.Dec("l")),
            instrument.MakePrice(row.Dec("c")),
            GateFuturesVenue.MarketQuantity(instrument, row.Dec("v")),
            close,
            close);

    /// <summary>
    /// The funding a perpetual was charged at each settlement in a window, oldest first - which is the order
    /// everything that stores history expects and the order every other venue is read in, while the venue answers
    /// newest first.
    /// </summary>
    public static Task<IReadOnlyList<FundingRateUpdate>> FetchFundingRatesAsync(
        GateHttp http,
        MarketKey marketKey,
        DateTimeOffset start,
        DateTimeOffset? end = null,
        CancellationToken ct = default) =>
        FetchFundingRatesAsync(
            http,
            marketKey,
            UnixNanos.FromDateTimeOffset(start),
            end is { } e ? UnixNanos.FromDateTimeOffset(e) : null,
            UnixNanos.FromDateTimeOffset(DateTimeOffset.UtcNow),
            ct);

    /// <summary>
    /// The funding settlements between <paramref name="start"/> and <paramref name="end"/>, oldest first.
    /// <para>
    /// The paging here is not the paging the endpoint looks like it has. Its <c>limit</c> accepts up to 1000 and is
    /// not what bounds an answer: one request returns the thirty days that FOLLOW <c>from</c>, whatever the limit
    /// says. Measured on three contracts with three different funding intervals - eight-hourly BTC_USDT answered 90
    /// rows, four-hourly ACT_USDT 180 and hourly CXMT_USDT 720 - which is thirty days in every case and nowhere near
    /// the thousand asked for. A loop that stopped when it received fewer rows than it asked for would read one
    /// month of a year and report it as the whole history, so the window is walked forward instead.
    /// </para>
    /// <para>
    /// The venue keeps 180 days. A <c>from</c> older than that is refused with "from time exceeds 180-day limit", so
    /// a request for a longer period is refused here, by the same rule and with a sentence that names it, rather
    /// than sent to be refused there.
    /// </para>
    /// </summary>
    public static Task<IReadOnlyList<FundingRateUpdate>> FetchFundingRatesAsync(
        GateHttp http,
        MarketKey marketKey,
        UnixNanos? start,
        UnixNanos? end,
        UnixNanos now,
        CancellationToken ct = default) =>
        FetchFundingRatesAsync(http, marketKey, start, end, now, null, ct);

    /// <summary>
    /// As above, with the caller's limit: a tail asked for without a start walks backwards a
    /// window at a time and stops once it holds that many settlements, instead of reading the
    /// whole 180 days to answer for the latest one.
    /// </summary>
    internal static async Task<IReadOnlyList<FundingRateUpdate>> FetchFundingRatesAsync(
        GateHttp http,
        MarketKey marketKey,
        UnixNanos? start,
        UnixNanos? end,
        UnixNanos now,
        int? limit,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (http.ProductType != GateProductType.Futures)
        {
            throw new ArgumentException(
                "Only Gate's perpetual contracts are charged funding. Its dated contracts settle at expiry instead, "
                + "and its spot pairs are not margined at all - neither market publishes a funding history.",
                nameof(http));
        }

        long windowSeconds = (long)GateVenue.FundingWindow.TotalSeconds;
        long earliest = (now.Value / UnixNanos.NanosPerSecond) - (long)GateVenue.FundingHistoryReach.TotalSeconds;
        long last = Math.Min((end ?? now).Value, now.Value) / UnixNanos.NanosPerSecond;
        long first = start is { } from ? from.Value / UnixNanos.NanosPerSecond : earliest;

        if (start is not null && first < earliest)
        {
            throw new ArgumentOutOfRangeException(
                nameof(start),
                start,
                string.Create(CultureInfo.InvariantCulture, $"Gate keeps {GateVenue.FundingHistoryReach.TotalDays:0} days of funding history for a contract and ")
                + "refuses a request that reaches further back. Ask for a window inside that, or read the rest from "
                + "a stored catalog.");
        }

        List<FundingRateUpdate> rates = new();
        // With a start, the window is walked forward from it. Without one, the tail is walked
        // backwards from the end: beginning a single window back, as this once did, silently
        // cut a tail longer than thirty days down to thirty, though the venue keeps 180.
        List<long> cursors = new();
        if (start is not null)
        {
            for (long cursor = first; cursor <= last; cursor += windowSeconds)
            {
                cursors.Add(cursor);
            }
        }
        else if (last >= earliest)
        {
            for (long cursor = Math.Max(earliest, last - windowSeconds); ; cursor = Math.Max(earliest, cursor - windowSeconds))
            {
                cursors.Add(cursor);
                if (cursor == earliest)
                {
                    break;
                }
            }
        }

        foreach (long cursor in cursors)
        {
            Dictionary<string, string> query = new(StringComparer.Ordinal)
            {
                ["contract"] = GateFuturesVenue.ToRawSymbol(marketKey),
                ["from"] = cursor.ToString(CultureInfo.InvariantCulture),
                ["limit"] = GateVenue.FundingPage.ToString(CultureInfo.InvariantCulture),
            };

            JsonElement data = await http
                .GetPublicAsync(GateFuturesVenue.FuturesPrefix + "/funding_rate", query, ct)
                .ConfigureAwait(false);

            if (data.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            foreach (JsonElement row in data.EnumerateArray())
            {
                // Seconds, as everywhere on this venue, and the venue stamps some settlements one second past the
                // hour - so the stamp is carried as it is rather than snapped to an interval it might not sit on.
                UnixNanos at = row.Seconds("t");
                if (at.Value > last * UnixNanos.NanosPerSecond || (start is { } lower && at < lower))
                {
                    continue;
                }

                rates.Add(new FundingRateUpdate(marketKey, row.Dec("r"), null, at, at));
            }

            if (start is null && limit is { } wanted && rates.DistinctBy(r => r.EventTime).Count() >= wanted)
            {
                break;
            }
        }

        return [.. rates.DistinctBy(r => r.EventTime).OrderBy(r => r.EventTime.Value)];
    }
}
