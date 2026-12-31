using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Bitget;

/// <summary>
/// Bitget history read the way a running node reads it, without a node. The data client answers <c>RequestBars</c> and
/// <c>RequestFundingRates</c> with these methods, and anything that stores history - a catalog download, a tool -
/// calls the same ones, so what is stored and what a node receives can never disagree about the venue's behaviour.
/// <para>
/// Paging, page sizes and ordering are venue behaviour and belong here rather than in whatever wants the data: a
/// second copy elsewhere is a copy that stops matching this one the day the venue changes a default.
/// </para>
/// </summary>
public static class BitgetHistory
{
    /// <summary>
    /// Where closed candles answer. There are two candle endpoints on each market and this is the one that holds the
    /// venue's whole history; see <see cref="BitgetVenue.HistoryCandlePage"/> for what the other one does instead.
    /// </summary>
    public const string SpotHistoryCandlesPath = "/api/v2/spot/market/history-candles";

    /// <summary>Where closed candles answer on the derivative markets.</summary>
    public const string FuturesHistoryCandlesPath = "/api/v2/mix/market/history-candles";

    /// <summary>Where the funding a perpetual has charged answers. The derivative markets only.</summary>
    public const string FundingHistoryPath = "/api/v2/mix/market/history-fund-rate";

    /// <summary>
    /// Closed bars between <paramref name="start"/> and <paramref name="end"/>, oldest first: the candle history a node
    /// receives, fetched without one.
    /// </summary>
    public static Task<IReadOnlyList<Bar>> FetchBarsAsync(BitgetHttp http, Instrument instrument, CandleSeries candleSeries, DateTimeOffset start, DateTimeOffset end, CancellationToken ct = default) =>
        FetchBarsAsync(http, instrument, candleSeries, UnixNanos.FromDateTimeOffset(start), UnixNanos.FromDateTimeOffset(end), null, UnixNanos.FromDateTimeOffset(DateTimeOffset.UtcNow), ct);

    /// <summary>
    /// Closed bars, oldest first, the newest <paramref name="limit"/> of them when a limit is given; one page of the
    /// venue's own size when there is neither a limit nor a start.
    /// <para>
    /// Three measured facts shape this, and each of them is the kind that produces plausible wrong answers rather than
    /// an error.
    /// </para>
    /// <para>
    /// The endpoint answers CLOSED candles only. Asked with an end inside the current minute it stopped at the
    /// previous one, so the candle still forming is never in the answer and nothing has to be trimmed off it. Its
    /// sibling <c>market/candles</c> does include it, which is one of the reasons the two are not interchangeable.
    /// </para>
    /// <para>
    /// It ignores <c>startTime</c> entirely. Asked for a window a year old with both ends given it returned two
    /// hundred rows ENDING at the end and beginning before the start, and asked with a start alone it returned the
    /// newest rows it had - and the spot endpoint refuses the request outright without an end. So only the end is
    /// sent, the window is walked backwards from it a page at a time, and which rows belong is decided by the shared
    /// rule rather than by the venue.
    /// </para>
    /// <para>
    /// The end bounds a candle by its CLOSE, and excludes the moment itself: asked to end at 04:00:00.001 it answers
    /// with the candle that opened at 03:00 and not the one that opened at 04:00. So the bound sent reaches past the
    /// CLOSE of the last candle wanted - one interval and one millisecond beyond its open.
    /// </para>
    /// <para>
    /// It was read as bounding the OPEN until somebody counted the bars. The difference is one candle at the newest
    /// end of every window, which is the one a run is about to act on: asked for two days of hourly bars this venue
    /// answered 49 where the other seven answered 50, successfully, with the missing bar being the most recent.
    /// Asking for one interval more is safe because BarWindow.Closed trims whatever is past the end and whatever has
    /// not closed yet, which is how the other helpers absorb their own endpoints' quirks.
    /// </para>
    /// </summary>
    public static async Task<IReadOnlyList<Bar>> FetchBarsAsync(
        BitgetHttp http,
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

        long interval = candleSeries.Spec.IsTimeAggregated ? candleSeries.Spec.IntervalNanos : 0;
        if (interval <= 0)
        {
            throw new ArgumentException($"Bar type {candleSeries} is not time-aggregated; Bitget history has time bars only.", nameof(candleSeries));
        }

        // No limit and a start means "the window", not "a page of it": this endpoint answers backwards from its end,
        // so a page cap with a start given would return the LAST page of the window and silently drop the beginning.
        int wanted = BarWindow.Wanted(limit, start, BitgetVenue.HistoryCandlePage);
        long lastOpen = Math.Min((end ?? now).Value, now.Value);
        long? startMs = start is { } from ? from.ToMilliseconds() : null;
        // Past the CLOSE of the last candle wanted, not past its open: the venue keeps candles whose close is at or
        // before this, so a bound at the last open asks for the candle before the one asked for.
        long endExclusiveMs = NextOpenMs(candleSeries.Spec, lastOpen / UnixNanos.NanosPerMillisecond) + 1;

        List<Bar> bars = [];
        HashSet<long> eligible = [];
        while ((start is not null || eligible.Count < wanted) && endExclusiveMs > 0)
        {
            JsonElement data = await CandlesAsync(http, candleSeries, endExclusiveMs, ct).ConfigureAwait(false);
            int count = 0;
            long oldest = long.MaxValue;
            foreach (JsonElement row in data.EnumerateArray())
            {
                count++;
                long openMs = row[0].LongValue();
                oldest = Math.Min(oldest, openMs);
                UnixNanos close = UnixNanos.FromMilliseconds(NextOpenMs(candleSeries.Spec, openMs));
                if (!ValidCandle(row) || close > now || openMs > lastOpen / UnixNanos.NanosPerMillisecond || !eligible.Add(openMs))
                {
                    continue;
                }

                bars.Add(new Bar(
                    candleSeries,
                    instrument.MakePrice(row[1].DecValue()),
                    instrument.MakePrice(row[2].DecValue()),
                    instrument.MakePrice(row[3].DecValue()),
                    instrument.MakePrice(row[4].DecValue()),

                    // Index five is the volume in base currency on both markets. The spot row has eight columns and
                    // the derivative row seven - spot adds a USDT-converted turnover the derivatives leave out - but
                    // the first six are the same fields in the same order, so one reader serves both.
                    instrument.MakeQuantity(row[5].DecValue()),
                    close,
                    close));
            }

            // Bitget caps long intervals by elapsed days as well as row count. A short page may
            // have a predecessor. Require strictly older pages even if the server ignores endTime.
            if (count == 0 || oldest >= endExclusiveMs || (startMs is { } s && oldest < s))
            {
                break;
            }

            // The oldest open of this page is exactly the bound that asks for what came before it: the bound keeps
            // candles closing at or before it, and the candle closing at this open is the next one older. This step
            // was right even while the first bound was wrong, which is why only the newest bar of a window was lost.
            endExclusiveMs = oldest;
        }

        return BarWindow.Capped(BarWindow.Closed(bars, candleSeries, start, end, now), start, wanted);
    }

    internal static long NextOpenMs(SamplingRule spec, long openMs) =>
        spec.Aggregation == SamplingMethod.Month
            ? DateTimeOffset.FromUnixTimeMilliseconds(openMs).AddMonths(spec.Step).ToUnixTimeMilliseconds()
            : openMs + spec.IntervalNanos / UnixNanos.NanosPerMillisecond;

    // Settlements are stamped in whole milliseconds. Round the inclusive
    // lower bound up so an earlier settlement cannot consume the requested limit.
    internal static long? FirstFundingMillisecond(UnixNanos? start) =>
        start is { } s ? s.ToMilliseconds() + (s.Value % UnixNanos.NanosPerMillisecond > 0 ? 1 : 0) : null;

    internal static bool ValidCandle(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 6) { return false; }
        decimal open = row[1].DecValue(), high = row[2].DecValue(), low = row[3].DecValue(), close = row[4].DecValue();
        return low > 0m && low <= Math.Min(open, close) && high >= Math.Max(open, close) && row[5].DecValue() >= 0m;
    }

    private static Task<JsonElement> CandlesAsync(BitgetHttp http, CandleSeries candleSeries, long endExclusiveMs, CancellationToken ct)
    {
        Dictionary<string, string> query = http.Query(
            ("symbol", http.ToRawSymbol(candleSeries.MarketKey)),
            ("granularity", BitgetVenue.RestGranularity(candleSeries.Spec, http.ProductType)),
            ("endTime", endExclusiveMs.ToString(CultureInfo.InvariantCulture)),
            ("limit", BitgetVenue.HistoryCandlePage.ToString(CultureInfo.InvariantCulture)));

        string path = http.ProductType == BitgetProductType.Spot ? SpotHistoryCandlesPath : FuturesHistoryCandlesPath;
        return http.GetPublicAsync(path, query, ct);
    }

    /// <summary>
    /// Every funding settlement charged between <paramref name="start"/> and <paramref name="end"/>, oldest first.
    /// </summary>
    public static Task<IReadOnlyList<FundingRateUpdate>> FetchFundingRatesAsync(
        BitgetHttp http,
        MarketKey marketKey,
        DateTimeOffset start,
        DateTimeOffset? end = null,
        CancellationToken ct = default) =>
        FetchFundingRatesAsync(
            http,
            marketKey,
            FirstFundingMillisecond(UnixNanos.FromDateTimeOffset(start)),
            end is { } e ? UnixNanos.FromDateTimeOffset(e).ToMilliseconds() : null,
            null,
            ct);

    /// <summary>
    /// The funding settlements of a perpetual, oldest first.
    /// <para>
    /// This endpoint takes no window at all - no start, no end, no cursor. It pages by page NUMBER, newest first, and
    /// the walk stops when a page comes back short or reaches past the start asked for. Bounding it by
    /// <see cref="BitgetVenue.MaxFundingPages"/> is deliberate: paging by number has no natural end, so an answer that
    /// never shortened would loop for ever.
    /// </para>
    /// <para>
    /// The page size is the venue's own and not the caller's, because asking for more is SILENTLY reduced. Asked for
    /// 200 and for 500 the venue answered 100 rows and code 00000 both times, with no warning. A loop that compared
    /// what came back with what it asked for would read the first page as the end of history.
    /// </para>
    /// </summary>
    public static async Task<IReadOnlyList<FundingRateUpdate>> FetchFundingRatesAsync(
        BitgetHttp http,
        MarketKey marketKey,
        long? startMs,
        long? endMs,
        int? limit,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (http.ProductType == BitgetProductType.Spot)
        {
            throw new ArgumentException(
                "Bitget's spot market is charged no funding and has no funding history to fetch. Point the client at "
                + "one of the perpetual product types.",
                nameof(http));
        }

        List<FundingRateUpdate> rates = [];
        HashSet<long> timestamps = [];
        for (int page = BitgetVenue.FirstPage; page < BitgetVenue.FirstPage + BitgetVenue.MaxFundingPages; page++)
        {
            Dictionary<string, string> query = http.Query(
                ("symbol", http.ToRawSymbol(marketKey)),
                ("pageSize", BitgetVenue.FundingPage.ToString(CultureInfo.InvariantCulture)),
                ("pageNo", page.ToString(CultureInfo.InvariantCulture)));

            JsonElement data = await http.GetPublicAsync(FundingHistoryPath, query, ct).ConfigureAwait(false);
            if (data.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            int count = 0;
            long oldest = long.MaxValue;
            foreach (JsonElement row in data.EnumerateArray())
            {
                count++;
                long ms = row.Long("fundingTime");
                oldest = Math.Min(oldest, ms);
                if ((startMs is { } from && ms < from) || (endMs is { } to && ms > to) || !timestamps.Add(ms))
                {
                    continue;
                }

                UnixNanos at = UnixNanos.FromMilliseconds(ms);
                rates.Add(new FundingRateUpdate(marketKey, row.Dec("fundingRate"), null, at, at));
            }

            if (count < BitgetVenue.FundingPage
                || oldest == long.MaxValue
                || (startMs is { } begins && oldest <= begins)
                || (startMs is null && limit is { } asked && rates.Count >= asked))
            {
                break;
            }
        }

        var ordered = rates.OrderBy(r => r.EventTime.Value);
        return limit is not { } max
            ? [.. ordered]
            : [.. (startMs is null ? ordered.TakeLast(max) : ordered.Take(max))];
    }
}
