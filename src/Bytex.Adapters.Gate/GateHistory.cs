using System.Globalization;
using System.Text.Json;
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

        long interval = candleSeries.Spec.IntervalNanos;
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

        // With a start the window is given. Without one the caller wants the newest `take`, so the walk begins that
        // many intervals before the end; a limit large enough to overflow the multiplication means "as much as there
        // is", and walking back to the epoch answers that without arithmetic nobody can check.
        long back = take > int.MaxValue / 2 ? lastOpenSeconds : take * intervalSeconds;
        long cursor = start is { } from
            ? Math.Max(0, (from.Value / UnixNanos.NanosPerSecond) - intervalSeconds)
            : Math.Max(0, lastOpenSeconds - back);

        List<Bar> bars = new();
        while (cursor <= lastOpenSeconds)
        {
            long windowEnd = Math.Min(lastOpenSeconds, cursor + (span * intervalSeconds));
            JsonElement data = await CandlesAsync(http, candleSeries, cursor, windowEnd, ct).ConfigureAwait(false);
            int count = 0;
            foreach (JsonElement row in data.EnumerateArray())
            {
                count++;
                long openSeconds = spot ? row[0].LongValue() : row.Long("t");
                UnixNanos close = new((openSeconds * UnixNanos.NanosPerSecond) + interval);
                bars.Add(spot ? SpotBar(row, candleSeries, instrument, close) : DerivativeBar(row, candleSeries, instrument, close));
            }

            // Nothing in this window means the venue holds nothing before it either: it writes a flat candle for
            // every interval a listed contract has existed through, so an empty answer is the start of its history.
            if (count == 0)
            {
                break;
            }

            cursor = windowEnd + intervalSeconds;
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
            GateFuturesVenue.ToQuantity(instrument, row.Dec("v")),
            close,
            close);

    /// <summary>
    /// The rows of a public trade read for a window, as the venue sends them: newest first.
    /// <para>
    /// Both trade reads take a window - `from` and `to` in whole seconds, `to` exclusive - and answer at most
    /// <see cref="TradePage"/> rows of it, the newest. Asked with no window they answer the newest hundred trades and
    /// nothing older, so a request for an earlier period has to be sent as one: filtering the newest hundred by an
    /// earlier window leaves nothing, which reads as a period nobody traded in. A window holding more than one
    /// answer is walked back from its end, each request ending after the second of the oldest trade the last one
    /// returned, because an answer can stop part way through a second.
    /// </para>
    /// </summary>
    internal static async Task<IReadOnlyList<JsonElement>> TradeRowsAsync(
        GateHttp http,
        string path,
        string symbolField,
        string raw,
        UnixNanos? start,
        UnixNanos? end,
        int? limit,
        UnixNanos now,
        Func<JsonElement, UnixNanos> stamp,
        CancellationToken ct)
    {
        Dictionary<string, string> query = new(StringComparer.Ordinal) { [symbolField] = raw };
        if (start is null && end is null)
        {
            JsonElement recent = await http.GetPublicAsync(path, query, ct).ConfigureAwait(false);
            return recent.ValueKind == JsonValueKind.Array ? [.. recent.EnumerateArray()] : [];
        }

        long? from = start is { } s ? s.Value / UnixNanos.NanosPerSecond : null;
        long to = ((end ?? now).Value / UnixNanos.NanosPerSecond) + 1;
        int wanted = limit ?? TradePage;
        List<JsonElement> rows = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        int inWindow = 0;
        while (from is not { } bound || to > bound)
        {
            query["limit"] = TradePage.ToString(CultureInfo.InvariantCulture);
            query["to"] = to.ToString(CultureInfo.InvariantCulture);
            if (from is { } first)
            {
                query["from"] = first.ToString(CultureInfo.InvariantCulture);
            }

            JsonElement data = await http.GetPublicAsync(path, query, ct).ConfigureAwait(false);
            if (data.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            int count = 0;
            int added = 0;
            long oldest = long.MaxValue;
            foreach (JsonElement row in data.EnumerateArray())
            {
                count++;
                if (!seen.Add(row.Str("id")))
                {
                    continue;
                }

                added++;
                rows.Add(row);
                UnixNanos at = stamp(row);
                oldest = Math.Min(oldest, at.Value / UnixNanos.NanosPerSecond);
                if ((start is null || at >= start.Value) && (end is null || at <= end.Value))
                {
                    inWindow++;
                }
            }

            // A short answer reached the start of the window, and one that added nothing new cannot get further.
            // Without a start the newest trades are the ones wanted, so the walk stops once it holds enough of them.
            if (count < TradePage || added == 0 || (start is null && inWindow >= wanted))
            {
                break;
            }

            to = oldest + 1;
        }

        return rows;
    }

    /// <summary>The most rows one trade read answers with, on spot and on both derivative markets.</summary>
    private const int TradePage = 1000;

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
    public static async Task<IReadOnlyList<FundingRateUpdate>> FetchFundingRatesAsync(
        GateHttp http,
        MarketKey marketKey,
        UnixNanos? start,
        UnixNanos? end,
        UnixNanos now,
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
        long first = start is { } from ? from.Value / UnixNanos.NanosPerSecond : Math.Max(earliest, last - windowSeconds);

        if (first < earliest)
        {
            throw new ArgumentOutOfRangeException(
                nameof(start),
                start,
                string.Create(CultureInfo.InvariantCulture, $"Gate keeps {GateVenue.FundingHistoryReach.TotalDays:0} days of funding history for a contract and ")
                + "refuses a request that reaches further back. Ask for a window inside that, or read the rest from "
                + "a stored catalog.");
        }

        List<FundingRateUpdate> rates = new();
        long cursor = first;
        while (cursor <= last)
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
                if (at.Value > last * UnixNanos.NanosPerSecond)
                {
                    continue;
                }

                rates.Add(new FundingRateUpdate(marketKey, row.Dec("r"), null, at, at));
            }

            cursor += windowSeconds;
        }

        return [.. rates.DistinctBy(r => r.EventTime).OrderBy(r => r.EventTime.Value)];
    }
}
