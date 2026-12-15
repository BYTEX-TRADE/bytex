using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Kucoin;

/// <summary>
/// KuCoin's candle history read the way a running node sees it. The data client answers <c>RequestBars</c> with this, and
/// anything that stores history (a catalog download) should call it too, so stored bars and live bars never disagree
/// about what an interval looked like.
/// </summary>
public static class KucoinHistory
{
    private const int Page = KucoinVenue.CandlePage;
    private const int SeedPages = 5;

    /// <summary>
    /// Closed bars between <paramref name="start"/> and <paramref name="end"/>, oldest first: every bar that closes at or
    /// after <paramref name="start"/> and opens at or before <paramref name="end"/>, never the candle that is still forming.
    /// </summary>
    public static Task<IReadOnlyList<Bar>> FetchBarsAsync(KucoinHttp http, Instrument instrument, CandleSeries candleSeries, DateTimeOffset start, DateTimeOffset end, CancellationToken ct = default) =>
        FetchBarsAsync(http, instrument, candleSeries, UnixNanos.FromDateTimeOffset(start), UnixNanos.FromDateTimeOffset(end), null, UnixNanos.FromDateTimeOffset(DateTimeOffset.UtcNow), ct);

    /// <summary>
    /// Closed bars, oldest first, the newest <paramref name="limit"/> of them when a limit is given. As in the other
    /// adapters, <paramref name="end"/> bounds a candle's open time and <paramref name="start"/> its close time. The venue
    /// filters by a candle's start in seconds, returns at most 1500 rows newest first with close before high and low, and
    /// includes the candle that is still forming at <paramref name="now"/>, which is left out.
    /// <para>
    /// The venue shows an interval without a trade as a flat candle at the previous close with no volume, but it writes
    /// those candles only when the next trade comes, so quiet stretches are missing from its answer: the one since the
    /// last trade always, older ones on some pairs. The same flat bars are put in here, anywhere in the window, up to the
    /// last interval that has closed by <paramref name="now"/> and <paramref name="end"/>. When the window itself starts in
    /// a quiet stretch, the close before it is looked up so that the stretch is filled as well. The result is continuous
    /// from its first bar to its last.
    /// </para>
    /// </summary>
    public static async Task<IReadOnlyList<Bar>> FetchBarsAsync(KucoinHttp http, Instrument instrument, CandleSeries candleSeries, UnixNanos? start, UnixNanos? end, int? limit, UnixNanos now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(instrument);

        // One entry point for both of the venue's markets, because a caller storing history has an instrument and a
        // window and no business knowing that this venue answers for them out of two different APIs on two hosts.
        if (http.ProductType == KucoinProductType.Futures)
        {
            return await FetchFuturesBarsAsync(http, instrument, candleSeries, start, end, limit, now, ct).ConfigureAwait(false);
        }

        long interval = candleSeries.Spec.IntervalNanos;
        if (interval <= 0)
        {
            throw new ArgumentException($"Bar type {candleSeries} is not time-aggregated; KuCoin history has time bars only.", nameof(candleSeries));
        }

        long intervalSeconds = interval / UnixNanos.NanosPerSecond;
        long lastOpen = Math.Min((end ?? now).Value, now.Value);
        long lastClose = Math.Min(CloseOf(Floor(lastOpen, candleSeries.Spec, interval), candleSeries.Spec, interval), Floor(now.Value, candleSeries.Spec, interval));
        long endAt = lastOpen / UnixNanos.NanosPerSecond + 1;
        long? startAt = start is { } s ? Math.Max(0, s.Value / UnixNanos.NanosPerSecond - intervalSeconds) : null;
        int take = BarWindow.Wanted(limit, start, Page);

        List<Bar> bars = new();
        while (bars.Count < take)
        {
            long pageStart = Math.Max(startAt ?? 0, endAt - Page * intervalSeconds);
            JsonElement data = await CandlesAsync(http, candleSeries, pageStart, endAt, ct).ConfigureAwait(false);
            int count = 0;
            long oldest = long.MaxValue;
            foreach (JsonElement k in data.EnumerateArray())
            {
                count++;
                long open = k[0].LongValue();
                oldest = Math.Min(oldest, open);
                UnixNanos close = new(CloseOf(open * UnixNanos.NanosPerSecond, candleSeries.Spec, interval));
                if (open * UnixNanos.NanosPerSecond > lastOpen || close > now || (start is { } from && close < from))
                {
                    continue;
                }

                bars.Add(ToBar(k, candleSeries, instrument, close));
            }

            // No rows, the start of the range reached, or an answer that goes no further back than the last one.
            if (count == 0 || pageStart <= (startAt ?? 0) || oldest >= endAt)
            {
                break;
            }

            endAt = oldest;
        }

        List<Bar> ordered = bars.DistinctBy(b => b.EventTime).OrderBy(b => b.EventTime).ToList();

        if (start is { } windowStart)
        {
            long floor = Floor(windowStart.Value, candleSeries.Spec, interval);
            long firstClose = floor == windowStart.Value ? floor : CloseOf(floor, candleSeries.Spec, interval);
            long seedAt = OpenOf(firstClose, candleSeries.Spec, interval);
            if (firstClose <= lastClose && (ordered.Count == 0 || ordered[0].EventTime.Value > firstClose)
                && await CloseBeforeAsync(http, candleSeries, instrument, seedAt, ct).ConfigureAwait(false) is { } before)
            {
                // Stands where the bar before the window would be, carries the last close known there, and is dropped again.
                UnixNanos at = new(seedAt);
                ordered.Insert(0, new Bar(candleSeries, before, before, before, before, instrument.MakeQuantity(0m), at, at));
                List<Bar> seeded = FillQuietIntervals(ordered, candleSeries, instrument, interval, lastClose);
                seeded.RemoveAt(0);
                IReadOnlyList<Bar> window = BarWindow.Closed(seeded, candleSeries, start, end, now);
                return BarWindow.Capped(window, start, take);
            }
        }

        List<Bar> filled = FillQuietIntervals(ordered, candleSeries, instrument, interval, lastClose);
        IReadOnlyList<Bar> bounded = BarWindow.Closed(filled, candleSeries, start, end, now);
        return BarWindow.Capped(bounded, start, take);
    }

    private static Task<JsonElement> CandlesAsync(KucoinHttp http, CandleSeries candleSeries, long startAt, long endAt, CancellationToken ct) =>
        http.GetPublicAsync("/api/v1/market/candles", new Dictionary<string, string>
        {
            ["symbol"] = KucoinVenue.ToRawSymbol(candleSeries.MarketKey),
            ["type"] = KucoinVenue.Interval(candleSeries.Spec),
            ["startAt"] = startAt.ToString(CultureInfo.InvariantCulture),
            ["endAt"] = endAt.ToString(CultureInfo.InvariantCulture),
        }, ct);

    private static Bar ToBar(JsonElement k, CandleSeries candleSeries, Instrument instrument, UnixNanos close) =>
        new(candleSeries, instrument.MakePrice(k[1].DecValue()), instrument.MakePrice(k[3].DecValue()), instrument.MakePrice(k[4].DecValue()), instrument.MakePrice(k[2].DecValue()),
            instrument.MakeQuantity(k[5].DecValue()), close, close);

    /// <summary>
    /// When a candle that opens at <paramref name="open"/> closes. A month here is a CALENDAR month - the venue's
    /// 1month rows open on the 1st at 00:00 UTC - and not the engine's fixed thirty days, so stepping one by the
    /// interval would close July on 31 July and leave a day that the quiet-interval fill below reads as a missing
    /// bar. Every other length is the fixed interval it is on the venue.
    /// </summary>
    private static long CloseOf(long open, SamplingRule spec, long interval) =>
        spec.Aggregation == SamplingMethod.Month
            ? UnixNanos.FromDateTimeOffset(new UnixNanos(open).ToDateTimeOffset().AddMonths(spec.Step)).Value
            : open + interval;

    /// <summary>When a candle that closes at <paramref name="close"/> opened; <see cref="CloseOf"/> run backwards.</summary>
    private static long OpenOf(long close, SamplingRule spec, long interval) =>
        spec.Aggregation == SamplingMethod.Month
            ? UnixNanos.FromDateTimeOffset(new UnixNanos(close).ToDateTimeOffset().AddMonths(-spec.Step)).Value
            : close - interval;

    /// <summary>
    /// The open of the candle that <paramref name="at"/> falls in, on a grid of <paramref name="interval"/> that starts
    /// <paramref name="offset"/> after the epoch - or on the calendar, for a month.
    /// </summary>
    private static long Floor(long at, SamplingRule spec, long interval, long offset = 0)
    {
        if (spec.Aggregation != SamplingMethod.Month)
        {
            return ((at - offset) / interval * interval) + offset;
        }

        DateTimeOffset moment = new UnixNanos(at).ToDateTimeOffset();
        return UnixNanos.FromDateTimeOffset(new DateTimeOffset(moment.Year, moment.Month, 1, 0, 0, 0, TimeSpan.Zero)).Value;
    }

    /// <summary>The close of the newest candle that opened before <paramref name="beforeOpen"/>, looked for a few pages back.</summary>
    private static async Task<Price?> CloseBeforeAsync(KucoinHttp http, CandleSeries candleSeries, Instrument instrument, long beforeOpen, CancellationToken ct)
    {
        long intervalSeconds = candleSeries.Spec.IntervalNanos / UnixNanos.NanosPerSecond;
        long beforeOpenSeconds = beforeOpen / UnixNanos.NanosPerSecond;
        long endAt = beforeOpenSeconds;
        for (int page = 0; page < SeedPages && endAt > 0; page++)
        {
            long pageStart = Math.Max(0, endAt - Page * intervalSeconds);
            JsonElement data = await CandlesAsync(http, candleSeries, pageStart, endAt, ct).ConfigureAwait(false);
            long newest = long.MinValue;
            Price? close = null;
            foreach (JsonElement k in data.EnumerateArray())
            {
                long open = k[0].LongValue();
                if (open < beforeOpenSeconds && open > newest)
                {
                    newest = open;
                    close = instrument.MakePrice(k[2].DecValue());
                }
            }

            if (close is not null || pageStart == 0)
            {
                return close;
            }

            endAt = pageStart;
        }

        return null;
    }

    internal static List<Bar> FillQuietIntervals(List<Bar> bars, CandleSeries candleSeries, Instrument instrument, long interval, long lastClose)
    {
        if (bars.Count == 0 || interval <= 0)
        {
            return bars;
        }

        List<Bar> result = new(bars.Count);
        for (int i = 0; i < bars.Count; i++)
        {
            result.Add(bars[i]);
            long until = i + 1 < bars.Count ? bars[i + 1].EventTime.Value : lastClose + 1;
            Price close = bars[i].Close;
            for (long ts = CloseOf(bars[i].EventTime.Value, candleSeries.Spec, interval); ts < until && ts <= lastClose; ts = CloseOf(ts, candleSeries.Spec, interval))
            {
                UnixNanos at = new(ts);
                result.Add(new Bar(candleSeries, close, close, close, close, instrument.MakeQuantity(0m), at, at));
            }
        }

        return result;
    }

    // ----- futures -----
    //
    // Everything about a futures candle differs from a spot one, and every difference is silent rather than loud. The
    // row is [start, open, HIGH, LOW, close, volume, turnover] where spot is [start, open, CLOSE, HIGH, LOW, volume];
    // the answer is oldest first where spot is newest first; the start is in milliseconds where spot is in seconds;
    // the length is a number of minutes where spot is a word; and one request answers with 200 rows where spot gives
    // 1500 and this market's own documentation says 500. A fetch copied across from spot would return plausible bars
    // with open, high, low and close shuffled, in the wrong order, covering a fraction of the window asked for.
    //
    // The two agree on one thing, measured rather than assumed: an interval with no trade in it is simply absent from
    // the answer, and the venue never writes a zero-volume candle for it. ETHUSDCM returned 198 rows across 201
    // minutes with no zero-volume row among them. So the flat bars are put in here exactly as they are for spot, and
    // a caller cannot tell the two markets apart by the continuity of what comes back.

    /// <summary>
    /// Where this market's week candles start on the engine's seven-day grid. They open on MONDAY 00:00 UTC - measured
    /// on 2026-12-15, XBTUSDTM at granularity 10080 answered opens of 2026-11-09, 11-16 and 11-23 - while the grid
    /// counts from the epoch, a Thursday, four days earlier. Spot's week candles open on Thursday and need nothing.
    /// </summary>
    private static readonly long FuturesWeekOffset = 4L * UnixNanos.NanosPerDay;

    private static async Task<IReadOnlyList<Bar>> FetchFuturesBarsAsync(KucoinHttp http, Instrument instrument, CandleSeries candleSeries, UnixNanos? start, UnixNanos? end, int? limit, UnixNanos now, CancellationToken ct)
    {
        long interval = candleSeries.Spec.IntervalNanos;
        if (interval <= 0)
        {
            throw new ArgumentException($"Bar type {candleSeries} is not time-aggregated; KuCoin history has time bars only.", nameof(candleSeries));
        }

        long intervalMs = interval / UnixNanos.NanosPerMillisecond;
        long offset = candleSeries.Spec.Aggregation == SamplingMethod.Week ? FuturesWeekOffset : 0L;
        long lastOpen = Math.Min((end ?? now).Value, now.Value);
        long lastClose = Math.Min(CloseOf(Floor(lastOpen, candleSeries.Spec, interval, offset), candleSeries.Spec, interval), Floor(now.Value, candleSeries.Spec, interval, offset));
        long toMs = lastOpen / UnixNanos.NanosPerMillisecond;
        int take = BarWindow.Wanted(limit, start, KucoinFuturesVenue.CandlePage);

        // With a start the window is given. Without one the caller wants the newest `take`, so the window is walked
        // back far enough to hold them - and one interval further, because a candle is filtered by its start and the
        // one covering the boundary starts before it.
        long fromMs = start is { } s
            ? (s.Value / UnixNanos.NanosPerMillisecond) - intervalMs
            : toMs - ((take + 1L) * intervalMs);

        List<Bar> bars = new();
        long cursor = Math.Max(0, fromMs);
        while (cursor <= toMs)
        {
            JsonElement data = await FuturesCandlesAsync(http, candleSeries, cursor, toMs, ct).ConfigureAwait(false);
            int count = 0;
            long newest = long.MinValue;
            foreach (JsonElement k in data.EnumerateArray())
            {
                count++;
                long openMs = k[0].LongValue();
                newest = Math.Max(newest, openMs);
                long open = openMs * UnixNanos.NanosPerMillisecond;
                UnixNanos close = new(open + interval);
                if (open > lastOpen || close > now || (start is { } from && close < from))
                {
                    continue;
                }

                bars.Add(ToFuturesBar(k, candleSeries, instrument, close));
            }

            // Nothing there, or a page that did not fill and so reached the end of what the venue holds.
            if (count < KucoinFuturesVenue.CandlePage)
            {
                break;
            }

            cursor = newest + intervalMs;
        }

        List<Bar> ordered = bars.DistinctBy(b => b.EventTime).OrderBy(b => b.EventTime).ToList();

        if (start is { } windowStart)
        {
            long floor = Floor(windowStart.Value, candleSeries.Spec, interval, offset);
            long firstClose = floor == windowStart.Value ? floor : CloseOf(floor, candleSeries.Spec, interval);
            if (firstClose <= lastClose && (ordered.Count == 0 || ordered[0].EventTime.Value > firstClose)
                && await FuturesCloseBeforeAsync(http, candleSeries, instrument, firstClose - interval, ct).ConfigureAwait(false) is { } before)
            {
                UnixNanos at = new(firstClose - interval);
                ordered.Insert(0, new Bar(candleSeries, before, before, before, before, instrument.MakeQuantity(0m), at, at));
                List<Bar> seeded = FillQuietIntervals(ordered, candleSeries, instrument, interval, lastClose);
                seeded.RemoveAt(0);
                return BarWindow.Capped(BarWindow.Closed(seeded, candleSeries, start, end, now), start, take);
            }
        }

        List<Bar> filled = FillQuietIntervals(ordered, candleSeries, instrument, interval, lastClose);
        return BarWindow.Capped(BarWindow.Closed(filled, candleSeries, start, end, now), start, take);
    }

    private static Task<JsonElement> FuturesCandlesAsync(KucoinHttp http, CandleSeries candleSeries, long fromMs, long toMs, CancellationToken ct) =>
        http.GetPublicAsync("/api/v1/kline/query", new Dictionary<string, string>
        {
            ["symbol"] = KucoinFuturesVenue.ToRawSymbol(candleSeries.MarketKey),
            ["granularity"] = KucoinFuturesVenue.Granularity(candleSeries.Spec).ToString(CultureInfo.InvariantCulture),
            ["from"] = fromMs.ToString(CultureInfo.InvariantCulture),
            ["to"] = toMs.ToString(CultureInfo.InvariantCulture),
        }, ct);

    /// <summary>
    /// A futures row as a bar. The volume the venue reports is a number of contracts, turned into base currency here
    /// so that a bar off this venue measures the same thing as a bar off any other.
    /// </summary>
    private static Bar ToFuturesBar(JsonElement k, CandleSeries candleSeries, Instrument instrument, UnixNanos close) =>
        new(candleSeries,
            instrument.MakePrice(k[1].DecValue()),
            instrument.MakePrice(k[2].DecValue()),
            instrument.MakePrice(k[3].DecValue()),
            instrument.MakePrice(k[4].DecValue()),
            KucoinFuturesVenue.ToQuantity(instrument, k[5].DecValue()),
            close,
            close);

    /// <summary>The close of the newest candle that opened before <paramref name="beforeOpen"/>, looked for a few pages back.</summary>
    private static async Task<Price?> FuturesCloseBeforeAsync(KucoinHttp http, CandleSeries candleSeries, Instrument instrument, long beforeOpen, CancellationToken ct)
    {
        long interval = candleSeries.Spec.IntervalNanos;
        long intervalMs = interval / UnixNanos.NanosPerMillisecond;
        long beforeOpenMs = beforeOpen / UnixNanos.NanosPerMillisecond;
        long toMs = beforeOpenMs;
        for (int page = 0; page < SeedPages && toMs > 0; page++)
        {
            long fromMs = Math.Max(0, toMs - (KucoinFuturesVenue.CandlePage * intervalMs));
            JsonElement data = await FuturesCandlesAsync(http, candleSeries, fromMs, toMs, ct).ConfigureAwait(false);
            long newest = long.MinValue;
            Price? close = null;
            foreach (JsonElement k in data.EnumerateArray())
            {
                long openMs = k[0].LongValue();
                if (openMs < beforeOpenMs && openMs > newest)
                {
                    newest = openMs;
                    close = instrument.MakePrice(k[4].DecValue());
                }
            }

            if (close is not null || fromMs == 0)
            {
                return close;
            }

            toMs = fromMs;
        }

        return null;
    }

    /// <summary>
    /// The funding a perpetual was charged at each settlement in a window. The venue answers newest first here and
    /// oldest first for candles, on the same API; this returns oldest first, which is the order everything that
    /// stores history expects and the order every other venue is read in.
    /// </summary>
    public static Task<IReadOnlyList<FundingRateUpdate>> FetchFundingRatesAsync(
        KucoinHttp http,
        MarketKey marketKey,
        DateTimeOffset start,
        DateTimeOffset? end = null,
        CancellationToken ct = default) =>
        FetchFundingRatesAsync(
            http,
            marketKey,
            UnixNanos.FromDateTimeOffset(start).ToMilliseconds(),
            end is { } e ? UnixNanos.FromDateTimeOffset(e).ToMilliseconds() : null,
            ct);

    /// <inheritdoc cref="FetchFundingRatesAsync(KucoinHttp, MarketKey, DateTimeOffset, DateTimeOffset?, CancellationToken)"/>
    internal static async Task<IReadOnlyList<FundingRateUpdate>> FetchFundingRatesAsync(
        KucoinHttp http,
        MarketKey marketKey,
        long? startMs,
        long? endMs,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        long to = endMs ?? UnixNanos.FromDateTimeOffset(DateTimeOffset.UtcNow).ToMilliseconds();
        Dictionary<string, string> query = new(StringComparer.Ordinal)
        {
            ["symbol"] = KucoinFuturesVenue.ToRawSymbol(marketKey),
            ["from"] = (startMs ?? 0).ToString(CultureInfo.InvariantCulture),
            ["to"] = to.ToString(CultureInfo.InvariantCulture),
        };

        JsonElement data = await http.GetPublicAsync("/api/v1/contract/funding-rates", query, ct).ConfigureAwait(false);
        List<FundingRateUpdate> rates = new();
        if (data.ValueKind != JsonValueKind.Array)
        {
            return rates;
        }

        foreach (JsonElement row in data.EnumerateArray())
        {
            UnixNanos at = row.Ms("timepoint");
            rates.Add(new FundingRateUpdate(marketKey, row.Dec("fundingRate"), null, at, at));
        }

        return [.. rates.DistinctBy(r => r.EventTime).OrderBy(r => r.EventTime.Value)];
    }
}
