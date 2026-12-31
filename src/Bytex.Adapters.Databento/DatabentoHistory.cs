using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Network;

namespace Bytex.Adapters.Databento;

/// <summary>
/// Bars from this vendor for a caller that has no node: an instrument, a period, and a key.
///
/// <para>
/// Every venue adapter here offers this shape, because a host downloads history from a service rather than from a
/// running node. A data vendor that needed a node standing up to answer would be the one source in the catalogue
/// that did.
/// </para>
///
/// <para>
/// The two window rules are the shared ones rather than this adapter's own. They were written per adapter once and
/// drifted immediately: one copy answered "the last six months" with the last thousand bars, successfully, and two
/// others took the FIRST n of what they had collected - correct only because they collected exactly n. A vendor is
/// no more exempt from that than a venue.
/// </para>
/// </summary>
public static class DatabentoHistory
{
    /// <summary>
    /// Bars for one symbol over a period, at whichever aggregation this vendor publishes for that bar type.
    ///
    /// <para>
    /// The key is read from the environment when it is not given, so a host never has to hold one to ask for
    /// history. What comes back is bounded to bars that have CLOSED: a candle still forming is the one thing a
    /// stored bar must never be, because nothing downstream can tell it from a finished one.
    /// </para>
    /// </summary>
    public static Task<IReadOnlyList<Bar>> FetchBarsAsync(
        Instrument instrument,
        CandleSeries candleSeries,
        string symbol,
        string dataset,
        UnixNanos? start = null,
        UnixNanos? end = null,
        int? limit = null,
        string? apiKey = null,
        string baseUrl = "https://hist.databento.com",
        CancellationToken ct = default) =>
        FetchBarsAsync(instrument, candleSeries, symbol, dataset, start, end, limit, apiKey, baseUrl,
            "raw_symbol", UnixNanos.FromDateTimeOffset(DateTimeOffset.UtcNow), ct);

    internal static async Task<IReadOnlyList<Bar>> FetchBarsAsync(
        Instrument instrument, CandleSeries candleSeries, string symbol, string? dataset, UnixNanos? start,
        UnixNanos? end, int? limit, string? apiKey, string baseUrl, string symbolType, UnixNanos now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataset);

        if (instrument.Id != candleSeries.MarketKey)
        {
            throw new ArgumentException("The instrument must match the requested candle series.", nameof(instrument));
        }

        if (start > end || start > now || limit <= 0)
        {
            return [];
        }

        string schema = DatabentoDataClient.SchemaFor(candleSeries);
        string key = Secrets.Require(apiKey, DatabentoDataClient.EnvApiKey);

        // This vendor answers a range rather than a page, so what it returns is the window asked for. The shared
        // rule is still asked what to take, because a caller giving a limit with no start means the NEWEST that many
        // and a caller giving a start means the ones that follow it - and getting that backwards is a request that
        // succeeds while answering a different question.
        int take = BarWindow.Wanted(limit, start, 1000);

        // The vendor filters on inclusive opens and an exclusive end. The caller also
        // needs a bar that closes exactly at start or opens exactly at end.
        long interval = candleSeries.Spec.IntervalNanos;
        UnixNanos until = end is { } to && to < now ? new(to.Value + 1) : now;
        List<Bar> bars = new();
        var identity = new DatabentoDataClient.SingleInstrument();

        // Without a lower bound, read small adjoining ranges backwards through market closures.
        // Bound both the search and each request, since the vendor bills per byte.
        const int maxRowsPerRequest = 10_000;
        long steps = Math.Min(maxRowsPerRequest, take + 1L);
        // Allow at least a full trading week of empty windows even at one-second resolution.
        long weekInBars = TimeSpan.TicksPerDay * 7 * 100L / interval;
        long pageBudget = 16 + (weekInBars + take + maxRowsPerRequest - 1) / maxRowsPerRequest;
        for (int page = 0; ; page++)
        {
            long width = (long)Math.Min(until.Value, (decimal)steps * interval);
            UnixNanos first = start is { } from ? new(Math.Max(0, from.Value - interval)) : new(until.Value - width);
            await foreach (IReadOnlyDictionary<string, string> row in DatabentoDataClient
                .FetchRowsAsync(baseUrl, key, dataset, symbolType, schema, symbol, first, until, identity, ct)
                .ConfigureAwait(false))
            {
                if (DatabentoDataClient.BarFrom(row, instrument, candleSeries) is { } bar)
                {
                    bars.Add(bar);
                }
            }

            IReadOnlyList<Bar> closed = BarWindow.Closed(bars, candleSeries, start, end, now);
            if (start.HasValue || closed.Count >= take || first.Value <= 0 || page + 1 >= pageBudget)
            {
                return BarWindow.Capped(closed, start, take);
            }

            until = first;
            steps = Math.Min(maxRowsPerRequest, steps * 2);
        }
    }
}
