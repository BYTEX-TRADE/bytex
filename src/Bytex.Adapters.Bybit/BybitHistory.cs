using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Bybit;

/// <summary>
/// Bybit history read the way a running node reads it, without a node. The data client answers
/// <c>RequestFundingRates</c> with this, and anything that stores history - a catalog download, a tool - calls the
/// same method, so what is stored and what a node receives can never disagree about a venue's behaviour.
/// <para>
/// Paging, ordering and page sizes are venue behaviour and belong here rather than in whatever wants the data: a
/// second copy elsewhere is a copy that silently stops matching this one the day the venue changes a default.
/// </para>
/// </summary>
public static class BybitHistory
{
    /// <summary>
    /// Closed bars between <paramref name="start"/> and <paramref name="end"/>, oldest first: the candle history a
    /// node receives, fetched without one.
    /// </summary>
    public static Task<IReadOnlyList<Bar>> FetchBarsAsync(BybitHttp http, Instrument instrument, CandleSeries candleSeries, DateTimeOffset start, DateTimeOffset end, CancellationToken ct = default) =>
        FetchBarsAsync(http, instrument, candleSeries, UnixNanos.FromDateTimeOffset(start), UnixNanos.FromDateTimeOffset(end), null, UnixNanos.FromDateTimeOffset(DateTimeOffset.UtcNow), ct);

    /// <summary>
    /// Closed bars, oldest first, the newest <paramref name="limit"/> of them when a limit is given; one page of the
    /// venue's own size when it is not.
    /// <para>
    /// The venue answers newest first, so each page is reversed and prepended, and the window is walked backwards
    /// from the end until a page comes back short or reaches the start. A bar is stamped at its close, which is its
    /// start plus the interval: the venue reports a candle by the time it opened.
    /// </para>
    /// </summary>
    public static async Task<IReadOnlyList<Bar>> FetchBarsAsync(
        BybitHttp http,
        Instrument instrument,
        CandleSeries candleSeries,
        UnixNanos? start,
        UnixNanos? end,
        int? limit,
        UnixNanos now,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(instrument);
        if (!BybitVenue.HasCandles(http.ProductType))
        {
            // Said here rather than let the venue say it. Measured: /v5/market/kline refuses category=option with
            // "params error: Category is invalid", and the option socket accepts a kline subscription, reports it
            // under successTopics and sends nothing - so a caller storing history would either read a category
            // error it cannot interpret or wait for candles that never arrive.
            throw new NotSupportedException(
                $"Bybit publishes no candles for its {http.Category} family, so there is no bar history to fetch. "
                + "Its option market has no kline endpoint and its kline socket topic delivers nothing for one.");
        }

        if (candleSeries.Spec.PriceType != PriceType.Last)
        {
            throw new NotSupportedException("Bybit trade klines require the last price.");
        }
        if (start > now || start > end) { return []; }
        List<Bar> bars = new();
        // No limit and a start means "the window", not "a page of it": this venue answers newest first, so a
        // page cap with a start given returned the LAST thousand bars of the window and dropped the beginning.
        int count = BarWindow.Wanted(limit, start, BybitVenue.KlinePage);
        bool monthly = candleSeries.Spec.Aggregation == SamplingMethod.Month;
        long intervalMs = monthly ? 31L * 86_400_000 : candleSeries.Spec.IntervalNanos / 1_000_000L;

        // As Binance: the venue filters by a candle's open, so the window is asked for one interval earlier and the
        // shared rule decides what belongs.
        long? from = start is { } widened ? Math.Max(0, widened.ToMilliseconds() - intervalMs) : null;
        long to = Math.Min((end ?? now).ToMilliseconds(), now.ToMilliseconds());
        HashSet<long> seen = [];
        while (count > 0 && to >= (from ?? 0) && (from.HasValue || bars.Count < count))
        {
            // The endpoint returns the newest rows. With a lower bound, even a full
            // page is only the tail of the request until the cursor reaches that bound.
            int asked = from.HasValue ? BybitVenue.KlinePage : Math.Min(BybitVenue.KlinePage, count - bars.Count);
            Dictionary<string, string> query = new()
            {
                ["category"] = http.Category,
                ["symbol"] = BybitVenue.ToRawSymbol(candleSeries.MarketKey),
                ["interval"] = BybitVenue.Interval(candleSeries.Spec),
                ["limit"] = asked.ToString(CultureInfo.InvariantCulture),
                ["end"] = to.ToString(CultureInfo.InvariantCulture),
            };
            if (from is { } s)
            {
                query["start"] = s.ToString(CultureInfo.InvariantCulture);
            }

            JsonElement result = await http.GetPublicAsync("/v5/market/kline", query, ct).ConfigureAwait(false);
            if (result.Str("category") != http.Category || result.Str("symbol") != query["symbol"])
            {
                throw new InvalidDataException(
                    $"Incomplete Bybit candle history for {http.Category} {query["symbol"]}. The page category or symbol is missing or mismatched.");
            }
            List<Bar> page = new();
            long oldest = long.MaxValue;
            int received = 0;
            foreach (JsonElement k in result.GetProperty("list").EnumerateArray())
            {
                long startMs = long.Parse(k[0].GetString()!, CultureInfo.InvariantCulture);
                oldest = Math.Min(oldest, startMs);
                received++;
                UnixNanos close = monthly
                    ? UnixNanos.FromDateTimeOffset(DateTimeOffset.FromUnixTimeMilliseconds(startMs).AddMonths(1))
                    : UnixNanos.FromMilliseconds(startMs).AddNanos(candleSeries.Spec.IntervalNanos);
                if (startMs > to || close > now || (start is { } first && close < first) || !seen.Add(startMs)) { continue; }
                page.Add(new Bar(candleSeries, instrument.MakePrice(k[1].DecValue()), instrument.MakePrice(k[2].DecValue()), instrument.MakePrice(k[3].DecValue()), instrument.MakePrice(k[4].DecValue()),
                    instrument.MakeQuantity(k[5].DecValue()), close, close));
            }

            if (received == 0 || oldest > to) { break; }
            page.Reverse();
            bars.InsertRange(0, page);
            if (bars.Count > count && from.HasValue) { bars.RemoveRange(count, bars.Count - count); }
            if (received < asked || oldest <= (from ?? 0)) { break; }
            to = oldest - 1;
        }

        return BarWindow.Capped(BarWindow.Closed(bars, candleSeries, start, end, now), start, count);
    }
    /// <summary>
    /// Every funding rate charged between <paramref name="start"/> and <paramref name="end"/>, oldest first.
    /// <para>
    /// `/v5/market/funding/history` answers newest first, two hundred rows to a page, so a period is walked backwards
    /// from its end - each page asking for what is older than the last - and turned round at the finish.
    /// </para>
    /// </summary>
    public static Task<IReadOnlyList<FundingRateUpdate>> FetchFundingRatesAsync(
        BybitHttp http,
        MarketKey marketKey,
        DateTimeOffset start,
        DateTimeOffset? end = null,
        CancellationToken ct = default) =>
        FetchFundingRatesAsync(
            http,
            marketKey,
            start.ToUnixTimeMilliseconds() + (start.Ticks % TimeSpan.TicksPerMillisecond == 0 ? 0 : 1),
            end is { } e ? UnixNanos.FromDateTimeOffset(e).ToMilliseconds() : null,
            null,
            ct);

    /// <inheritdoc cref="FetchFundingRatesAsync(BybitHttp, MarketKey, DateTimeOffset, DateTimeOffset?, CancellationToken)"/>
    internal static async Task<IReadOnlyList<FundingRateUpdate>> FetchFundingRatesAsync(
        BybitHttp http,
        MarketKey marketKey,
        long? startMs,
        long? endMs,
        int? limit,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (!BybitVenue.PaysFunding(http.ProductType))
        {
            // An empty list would read as "this instrument was never charged anything", which is a different
            // statement from "this market is never charged". Measured: the funding endpoint refuses category=option
            // with "Illegal category", and spot has no funding on any venue.
            throw new NotSupportedException(
                $"Bybit charges no funding on its {http.Category} family, so there is no funding history to fetch.");
        }

        if (limit is <= 0) { return []; }
        List<FundingRateUpdate> rates = new();
        long? until = endMs ?? (startMs.HasValue ? http.VenueTimeMs : null);
        HashSet<long> seen = [];
        while (true)
        {
            Dictionary<string, string> query = new()
            {
                ["category"] = http.Category,
                ["symbol"] = BybitVenue.ToRawSymbol(marketKey),
                ["limit"] = BybitVenue.FundingPage.ToString(CultureInfo.InvariantCulture),
            };
            if (startMs is { } begins)
            {
                query["startTime"] = begins.ToString(CultureInfo.InvariantCulture);
            }

            if (until is { } ends)
            {
                query["endTime"] = ends.ToString(CultureInfo.InvariantCulture);
            }

            JsonElement result = await http.GetPublicAsync("/v5/market/funding/history", query, ct).ConfigureAwait(false);
            JsonElement list = result.GetProperty("list");
            long oldest = long.MaxValue;
            foreach (JsonElement r in list.EnumerateArray())
            {
                if (r.Str("symbol") is { Length: > 0 } symbol && !string.Equals(symbol, query["symbol"], StringComparison.Ordinal)) { continue; }
                long ms = long.Parse(r.Str("fundingRateTimestamp"), CultureInfo.InvariantCulture);
                oldest = Math.Min(oldest, ms);
                if ((startMs.HasValue && ms < startMs.Value) || (until.HasValue && ms > until.Value) || !seen.Add(ms)) { continue; }
                UnixNanos ts = UnixNanos.FromMilliseconds(ms);
                rates.Add(new FundingRateUpdate(marketKey, r.Dec("fundingRate"), null, ts, ts));
            }

            if (oldest == long.MaxValue || list.GetArrayLength() < BybitVenue.FundingPage || oldest <= (startMs ?? 0)
                || (until.HasValue && oldest > until.Value)
                || (!startMs.HasValue && limit is { } wanted && rates.Count >= wanted))
            {
                break;
            }

            // One millisecond before the oldest of this page, or the same page comes back for ever.
            until = oldest - 1L;
        }

        rates.Sort((a, b) => a.EventTime.CompareTo(b.EventTime));
        if (limit is not { } cap) { return rates; }
        return startMs.HasValue ? [.. rates.Take(cap)] : [.. rates.TakeLast(cap)];
    }
}
