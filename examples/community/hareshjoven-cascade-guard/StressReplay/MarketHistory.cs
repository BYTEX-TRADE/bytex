using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bytex.Adapters.Bybit;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using Microsoft.Extensions.Logging.Abstractions;

namespace StressReplay;

/// <summary>Bars and funding for one Bybit linear perpetual, through the engine's own adapter and catalog.</summary>
public sealed record MarketHistory(Instrument Instrument, CandleSeries Series, IReadOnlyList<Bar> Bars, IReadOnlyList<FundingRateUpdate> Funding)
{
    private const int ChunkDays = 14;

    // Bybit answers 10016 in bursts that last from seconds to a minute.
    private const int Attempts = 20;

    public static CandleSeries SeriesFor(MarketKey key, int minutes) => new(key, new SamplingRule(minutes, SamplingMethod.Minute, PriceType.Last));

    public static async Task FetchAsync(string catalogPath, string symbol, int minutes, DateTimeOffset start, DateTimeOffset end, CancellationToken ct = default)
    {
        BybitDataClientConfig config = new() { ProductType = BybitProductType.Linear };
        using BybitHttp http = new(config, NullLogger.Instance);
        MarketKey key = BybitVenue.ToMarketKey(symbol, BybitProductType.Linear);
        BybitInstrumentProvider provider = new(http, config.ProductType, null, NullLogger.Instance);
        await provider.LoadAsync(key, ct).ConfigureAwait(false);
        Instrument instrument = provider.GetAll().Single(i => i.Id == key);
        List<(DateTimeOffset From, DateTimeOffset To)> chunks = [];
        for (DateTimeOffset from = start; from < end; from = from.AddDays(ChunkDays))
        {
            chunks.Add((from, from.AddDays(ChunkDays) < end ? from.AddDays(ChunkDays) : end));
        }

        ConcurrentDictionary<long, Bar> byTime = new();
        ParallelOptions four = new() { MaxDegreeOfParallelism = 4, CancellationToken = ct };
        await Parallel.ForEachAsync(chunks, four, async (chunk, token) =>
        {
            foreach (Bar bar in await RetryAsync(() => BybitHistory.FetchBarsAsync(http, instrument, SeriesFor(key, minutes), chunk.From, chunk.To, token), token).ConfigureAwait(false))
            {
                byTime[bar.EventTime.Value] = bar;
            }
        }).ConfigureAwait(false);

        List<Bar> bars = [.. byTime.OrderBy(b => b.Key).Select(b => b.Value)];
        IReadOnlyList<FundingRateUpdate> funding = await RetryAsync(() => BybitHistory.FetchFundingRatesAsync(http, key, start, end, ct), ct).ConfigureAwait(false);

        MarketArchive archive = new(catalogPath);
        await archive.WriteInstrumentsAsync([instrument], ct).ConfigureAwait(false);
        await archive.WriteBarsAsync(bars, ct).ConfigureAwait(false);
        await archive.WriteFundingRatesAsync(funding, ct).ConfigureAwait(false);
    }

    public static async Task<MarketHistory> LoadAsync(string catalogPath, string symbol, int minutes, CancellationToken ct = default)
    {
        MarketArchive archive = new(catalogPath);
        MarketKey key = BybitVenue.ToMarketKey(symbol, BybitProductType.Linear);
        CandleSeries series = SeriesFor(key, minutes);
        Instrument instrument = archive.Instruments().Single(i => i.Id == key);
        IReadOnlyList<Bar> bars = await archive.BarsAsync(series, ct: ct).ConfigureAwait(false);
        IReadOnlyList<FundingRateUpdate> funding = await archive.FundingRatesAsync(key, ct: ct).ConfigureAwait(false);
        return new MarketHistory(instrument, series, bars, funding);
    }

    /// <summary>A checksum of the values themselves, so two people can compare data without exchanging it.</summary>
    public string Checksum()
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (Bar b in Bars)
        {
            Append(hash, b.EventTime.Value, b.Open.Value, b.High.Value, b.Low.Value, b.Close.Value, b.Volume.Value);
        }

        foreach (FundingRateUpdate f in Funding)
        {
            Append(hash, f.EventTime.Value, f.Rate);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static async Task<T> RetryAsync<T>(Func<Task<T>> request, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await request().ConfigureAwait(false);
            }
            catch (Exception e) when (attempt < Attempts && e is (BybitApiException or HttpRequestException))
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(8, attempt)), ct).ConfigureAwait(false);
            }
        }
    }

    private static void Append(IncrementalHash hash, long time, params decimal[] values)
    {
        StringBuilder line = new(time.ToString(CultureInfo.InvariantCulture));
        foreach (decimal value in values)
        {
            line.Append(',').Append(value.ToString("0.############################", CultureInfo.InvariantCulture));
        }

        hash.AppendData(Encoding.UTF8.GetBytes(line.Append('\n').ToString()));
    }
}
