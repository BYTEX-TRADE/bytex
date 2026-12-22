using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Binance;

/// <summary>
/// Binance history read the way a running node reads it, without a node. The data client answers
/// <c>RequestFundingRates</c> with this, and anything that stores history - a catalog download, a tool - calls the
/// same method, so what is stored and what a node receives can never disagree about a venue's behaviour.
/// <para>
/// Paging, ordering and page sizes are venue behaviour and belong here rather than in whatever wants the data: a
/// second copy elsewhere is a copy that silently stops matching this one the day the venue changes a default.
/// </para>
/// </summary>
public static class BinanceHistory
{
    /// <summary>
    /// Closed bars between <paramref name="start"/> and <paramref name="end"/>, oldest first: the candle history a
    /// node receives, fetched without one.
    /// </summary>
    public static Task<IReadOnlyList<Bar>> FetchBarsAsync(BinanceHttp http, Instrument instrument, CandleSeries candleSeries, DateTimeOffset start, DateTimeOffset end, CancellationToken ct = default) =>
        FetchBarsAsync(http, instrument, candleSeries, UnixNanos.FromDateTimeOffset(start), UnixNanos.FromDateTimeOffset(end), null, UnixNanos.FromDateTimeOffset(DateTimeOffset.UtcNow), ct);

    /// <summary>
    /// Closed bars, oldest first, the newest <paramref name="limit"/> of them when a limit is given; one page of the
    /// venue's own size when it is not, which is what the venue gives for a request that names no count.
    /// <para>
    /// The direction the window is walked depends on whether a start was given, and it has to: with
    /// <c>startTime</c> set the venue answers from that time forwards, so the window is walked forwards from the
    /// start. Paging backwards from <c>endTime</c> in that case read the first page as the newest one, saw its first
    /// open at or before the start and stopped - losing everything after the first thousand bars of the window.
    /// </para>
    /// </summary>
    public static async Task<IReadOnlyList<Bar>> FetchBarsAsync(
        BinanceHttp http,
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

        if (candleSeries.Spec.PriceType != PriceType.Last)
        {
            throw new NotSupportedException("Binance trade klines require the last price.");
        }
        List<Bar> bars = new();
        HashSet<long> seen = [];
        int page = BinanceVenue.KlinePage(http.AccountType);
        // No limit and a start means "the window", not "a page of it". Defaulting to one page here made the
        // start/end overload - which documents itself as the bars between two times - return the first thousand and
        // stop, so anything filling a catalog with it got a silently shorter history and a backtest on it just
        // covered less time and looked fine. KuCoin's helper had this right; these two did not.
        int count = BarWindow.Wanted(limit, start, page);
        long intervalMs = candleSeries.Spec.Aggregation == SamplingMethod.Month
            ? 31L * 86_400_000 : candleSeries.Spec.IntervalNanos / 1_000_000L;

        // This venue filters by a candle's open time, so a window asked for from its own start comes back without the
        // bar that opens before it and closes inside it - the first moment of the period would be uncovered. One
        // interval earlier is asked for. Qualify actual closes before counting rows toward a cap.
        //
        // A candle row is the same twelve fields on all three families, and all three stamp element 0 with the
        // OPEN and element 6 with the CLOSE, in milliseconds, the close being one millisecond short of the next
        // open - measured on the coin-margined family on 2026-09-25 as 59,999 between them on a minute bar. The
        // close plus that millisecond is the bar's real end, which is what a bar is stamped with below. What
        // element 5 MEANS differs - base units on spot and USD-margined futures, a number of contracts on the
        // coin-margined one - and it needs no branch here, because it is the unit that family's instrument is
        // sized in either way.
        long? from = start is { } s ? Math.Max(0, s.ToMilliseconds() - intervalMs) : null;
        long to = Math.Min((end ?? now).ToMilliseconds(), now.ToMilliseconds());
        if (start is { } first && (first > now || (end is { } last && first > last))) { return []; }

        if (from is { } forwardFrom)
        {
            long cursor = forwardFrom;
            while (bars.Count < count && cursor <= to)
            {
                int want = Math.Min(page, count - bars.Count);
                Dictionary<string, string> forward = new()
                {
                    ["symbol"] = BinanceVenue.ToRawSymbol(candleSeries.MarketKey),
                    ["interval"] = BinanceVenue.Interval(candleSeries.Spec),
                    ["limit"] = want.ToString(CultureInfo.InvariantCulture),
                    ["startTime"] = cursor.ToString(CultureInfo.InvariantCulture),
                    ["endTime"] = to.ToString(CultureInfo.InvariantCulture),
                };

                using JsonDocument forwardDoc = await http.GetPublicAsync(http.Prefix + "/klines", forward, BinanceVenue.Weights.Klines, ct).ConfigureAwait(false);
                int read = 0;
                long lastOpen = long.MinValue;
                foreach (JsonElement k in forwardDoc.RootElement.EnumerateArray())
                {
                    read++;
                    long open = k[0].GetInt64();
                    lastOpen = Math.Max(lastOpen, open);
                    UnixNanos closed = UnixNanos.FromMilliseconds(k[6].GetInt64() + 1);
                    if (open < cursor || open > to || closed > now || closed < start!.Value || !seen.Add(open)) { continue; }
                    bars.Add(new Bar(candleSeries, instrument.MakePrice(k[1].DecValue()), instrument.MakePrice(k[2].DecValue()), instrument.MakePrice(k[3].DecValue()),
                        instrument.MakePrice(k[4].DecValue()), instrument.MakeQuantity(k[5].DecValue()), closed, closed));
                }

                if (read == 0 || read < want || lastOpen < cursor)
                {
                    // The venue had nothing more to give inside the window.
                    break;
                }

                cursor = lastOpen + 1;
            }

            return BarWindow.Capped(BarWindow.Closed(bars, candleSeries, start, end, now), start, count);
        }

        while (bars.Count < count && to >= 0)
        {
            int asked = Math.Min(page, count - bars.Count);
            Dictionary<string, string> query = new()
            {
                ["symbol"] = BinanceVenue.ToRawSymbol(candleSeries.MarketKey),
                ["interval"] = BinanceVenue.Interval(candleSeries.Spec),
                ["limit"] = asked.ToString(CultureInfo.InvariantCulture),
                ["endTime"] = to.ToString(CultureInfo.InvariantCulture),
            };

            using JsonDocument doc = await http.GetPublicAsync(http.Prefix + "/klines", query, BinanceVenue.Weights.Klines, ct).ConfigureAwait(false);
            List<Bar> pageBars = new();
            foreach (JsonElement k in doc.RootElement.EnumerateArray())
            {
                UnixNanos close = UnixNanos.FromMilliseconds(k[6].GetInt64() + 1);
                long open = k[0].GetInt64();
                if (open > to || close > now || !seen.Add(open)) { continue; }
                pageBars.Add(new Bar(candleSeries, instrument.MakePrice(k[1].DecValue()), instrument.MakePrice(k[2].DecValue()), instrument.MakePrice(k[3].DecValue()), instrument.MakePrice(k[4].DecValue()),
                    instrument.MakeQuantity(k[5].DecValue()), close, close));
            }

            if (doc.RootElement.GetArrayLength() == 0)
            {
                break;
            }

            bars.InsertRange(0, pageBars);
            long firstOpen = doc.RootElement[0][0].GetInt64();
            if (firstOpen > to) { break; }
            to = firstOpen - 1;
            if (doc.RootElement.GetArrayLength() < asked)
            {
                // Fewer rows than were asked for: the venue has nothing older inside the window.
                break;
            }
        }

        return BarWindow.Capped(BarWindow.Closed(bars, candleSeries, start, end, now), start, count);
    }
    /// <summary>
    /// Every funding rate charged between <paramref name="start"/> and <paramref name="end"/>, oldest first.
    /// <para>
    /// The venue's <c>fundingRate</c> read answers oldest first, a thousand rows to a page, so a period longer than
    /// that is walked forwards from where the last page ended. Only a futures host has the endpoint: spot pays no
    /// funding. Both futures hosts serve it under their own prefix, which is why the path is the client's rather
    /// than written out here.
    /// </para>
    /// <para>
    /// Measured on the coin-margined family on 2026-09-25: 1,000 rows came back for a limit of 1,000 from a start
    /// in 2021 and 1,001 was refused, so the page size is the same; asked with no limit at all it answers 500
    /// rather than the USD-margined family's 100, which is why the limit is always sent rather than left to the
    /// venue. A DATED contract of that family answers an empty array - BTCUSD_261225 returned <c>[]</c> - which is
    /// correct and not a gap: a contract that delivers converges by delivering and is charged no funding.
    /// </para>
    /// </summary>
    public static Task<IReadOnlyList<FundingRateUpdate>> FetchFundingRatesAsync(
        BinanceHttp http,
        MarketKey marketKey,
        DateTimeOffset start,
        DateTimeOffset? end = null,
        CancellationToken ct = default) =>
        FetchFundingRatesAsync(
            http,
            marketKey,
            UnixNanos.FromDateTimeOffset(start).ToMilliseconds(),
            end is { } e ? UnixNanos.FromDateTimeOffset(e).ToMilliseconds() : null,
            null,
            ct);

    /// <inheritdoc cref="FetchFundingRatesAsync(BinanceHttp, MarketKey, DateTimeOffset, DateTimeOffset?, CancellationToken)"/>
    internal static async Task<IReadOnlyList<FundingRateUpdate>> FetchFundingRatesAsync(
        BinanceHttp http,
        MarketKey marketKey,
        long? startMs,
        long? endMs,
        int? limit,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (startMs is null or <= 0)
        {
            return await FetchNewestFundingRatesAsync(http, marketKey, endMs, limit, ct).ConfigureAwait(false);
        }

        List<FundingRateUpdate> rates = new();
        if (limit is <= 0) { return rates; }
        // Missing and zero startTime both request only the latest 500 settlements.
        // Page forward from the first positive millisecond for complete or larger windows.
        bool tailPage = !startMs.HasValue && limit is <= 500;
        long from = Math.Max(1L, startMs ?? 1L);
        HashSet<long> seen = [];
        while (!endMs.HasValue || from <= endMs.Value)
        {
            int asked = BinanceVenue.FundingPage;
            if (limit is { } count && (startMs.HasValue || tailPage))
            {
                asked = Math.Min(asked, count - rates.Count);
                if (asked <= 0) { break; }
            }
            Dictionary<string, string> query = new()
            {
                ["symbol"] = BinanceVenue.ToRawSymbol(marketKey),
                ["limit"] = asked.ToString(CultureInfo.InvariantCulture),
            };
            if (!tailPage) { query["startTime"] = from.ToString(CultureInfo.InvariantCulture); }
            if (endMs is { } ends) { query["endTime"] = ends.ToString(CultureInfo.InvariantCulture); }

            using JsonDocument doc = await http.GetPublicAsync(http.Prefix + "/fundingRate", query, BinanceVenue.Weights.Trades, ct).ConfigureAwait(false);
            long newest = long.MinValue;
            foreach (JsonElement r in doc.RootElement.EnumerateArray())
            {
                long ms = r.Long("fundingTime");
                newest = Math.Max(newest, ms);
                if (ms < from || (endMs.HasValue && ms > endMs.Value) || !seen.Add(ms)) { continue; }
                UnixNanos ts = UnixNanos.FromMilliseconds(ms);
                rates.Add(new FundingRateUpdate(marketKey, r.Dec("fundingRate"), null, ts, ts));
            }
            if (tailPage || doc.RootElement.GetArrayLength() < asked || newest < from) { break; }
            from = checked(newest + 1L);
        }
        rates.Sort((a, b) => a.EventTime.CompareTo(b.EventTime));
        if (limit is not { } cap) { return rates; }
        return startMs is null ? [.. rates.TakeLast(cap)] : [.. rates.Take(cap)];
    }

    /// <summary>
    /// Funding with no start, walked BACKWARDS from the end and returned oldest first.
    /// <para>
    /// Without a start the venue answers the newest rows up to the end rather than the oldest, and at most five
    /// hundred of them whatever limit is sent - measured on 2026-12-16 on both futures hosts: a limit of 1,000 with no
    /// startTime, or with startTime=0, which it reads as none, answered 500. So a page shorter than the limit is not
    /// the beginning of the history, and a walk that stopped on one returned about five months of an eight-hourly
    /// perpetual's settlements as if they were all of them. Each page ends one millisecond before the oldest of the
    /// last, until one comes back empty or the limit is met.
    /// </para>
    /// </summary>
    private static async Task<IReadOnlyList<FundingRateUpdate>> FetchNewestFundingRatesAsync(
        BinanceHttp http,
        MarketKey marketKey,
        long? endMs,
        int? limit,
        CancellationToken ct)
    {
        List<List<FundingRateUpdate>> pages = new();
        int total = 0;
        long? before = endMs;
        while ((limit is not { } wanted || total < wanted) && before is not <= 0)
        {
            Dictionary<string, string> query = new()
            {
                ["symbol"] = BinanceVenue.ToRawSymbol(marketKey),
                ["limit"] = BinanceVenue.FundingPage.ToString(CultureInfo.InvariantCulture),
            };
            if (before is { } ends)
            {
                query["endTime"] = ends.ToString(CultureInfo.InvariantCulture);
            }

            using JsonDocument doc = await http.GetPublicAsync(http.Prefix + "/fundingRate", query, BinanceVenue.Weights.Trades, ct).ConfigureAwait(false);
            List<FundingRateUpdate> page = new();
            long oldest = long.MaxValue;
            foreach (JsonElement r in doc.RootElement.EnumerateArray())
            {
                long ms = r.Long("fundingTime");
                oldest = Math.Min(oldest, ms);
                UnixNanos ts = UnixNanos.FromMilliseconds(ms);
                page.Add(new FundingRateUpdate(marketKey, r.Dec("fundingRate"), null, ts, ts));
            }

            if (page.Count == 0)
            {
                break;
            }

            pages.Add(page);
            total += page.Count;
            before = oldest - 1L;
        }

        // Each page is oldest first and each is older than the one before it.
        List<FundingRateUpdate> rates = new(total);
        for (int i = pages.Count - 1; i >= 0; i--)
        {
            rates.AddRange(pages[i]);
        }

        return rates;
    }
}
