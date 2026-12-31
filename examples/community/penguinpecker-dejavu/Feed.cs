using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Microsoft.Extensions.Logging;

namespace Penguinpecker.Dejavu;

public sealed record FeedConfig : DataClientConfig
{
    /// <summary>The coins of the crowd book this month.</summary>
    public IReadOnlyList<string> Coins { get; init; } = [];

    public IReadOnlyList<string> RouterCoins { get; init; } = [];

    /// <summary>Coins still held that are in neither list. They get prices and payments until they are gone, but no crowd reading.</summary>
    public IReadOnlyList<string> Leaving { get; init; } = [];

    public IReadOnlyList<string> Venues { get; init; } = [];

    /// <summary>Where the last payment seen of each market is kept, so that a restart misses none. The last day is told again:
    /// the account knows what it has booked.</summary>
    public string? StateFile { get; init; }
}

public sealed class FeedFactory : IDataClientFactory
{
    public string Name => Feed.FactoryName;

    public Type ConfigType => typeof(FeedConfig);

    public IDataClient Create(ClientId clientId, DataClientConfig config, TradingRuntimeServices services) => new Feed(clientId, (FeedConfig)config, services);
}

/// <summary>
/// Live, what the catalog is in a backtest: closed 8-hour prices, funding that was really paid, the account ratio and DVOL.
/// The exchanges' own streams give the prices orders fill at. They cannot give this: the funding they stream is a forecast
/// repeated every second, and neither the ratio nor DVOL is streamed at all.
/// </summary>
public sealed class Feed : DataClientBase
{
    public const string FactoryName = "DEJAVU-FEED";
    public static readonly ClientId Client = new("FEED");

    private const long Slot = Markets.SlotMilliseconds;
    private const long Settling = 15_000; // exchanges take a few seconds to publish a bar or a payment

    private readonly FeedConfig _config;
    private readonly Exchanges _exchanges;
    private readonly Dictionary<string, long> _paidThrough = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly TimeSpan _patience;
    private Task _loop = Task.CompletedTask;
    private long _closedThrough;
    private long _fundingAsked;

    public Feed(ClientId clientId, FeedConfig config, TradingRuntimeServices services, HttpMessageHandler? handler = null, TimeSpan? pause = null)
        : base(clientId, null, services)
    {
        _config = config;
        HttpClient http = new(handler ?? new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(10) };
        _patience = (pause ?? TimeSpan.FromSeconds(2)) * 10;
        _exchanges = new Exchanges(new Asker(http, pause ?? TimeSpan.FromSeconds(2), _stop.Token).AskAsync);
    }

    private IEnumerable<string> HubCoins => _config.Coins.Union(_config.RouterCoins).Union(_config.Leaving);

    private IEnumerable<MarketKey> Perpetuals => HubCoins.Select(c => Markets.Perpetual(Markets.Hub, c))
        .Concat(_config.Venues.Where(v => v != Markets.Hub).SelectMany(v => _config.RouterCoins.Select(c => Markets.Perpetual(v, c))));

    private IEnumerable<MarketKey> Priced => Perpetuals.Concat(_config.RouterCoins.Select(Markets.Spot));

    public override Task ConnectAsync(CancellationToken ct)
    {
        foreach (MarketKey reading in Priced.Select(Markets.Closes).Concat(_config.Coins.Select(Markets.Crowd)).Append(Markets.Dvol))
        {
            HandleInstrument(Markets.Reading(reading));
        }

        long now = Clock.Timestamp.ToMilliseconds();
        _closedThrough = (now - Settling) / Slot * Slot; // a close of a moment ago is still to come
        if (_config.StateFile is { } path && File.Exists(path))
        {
            foreach ((string market, long time) in JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(path)) ?? [])
            {
                _paidThrough[market] = Math.Max(time - Markets.DayMilliseconds, now - (7 * Markets.DayMilliseconds));
            }
        }

        foreach (MarketKey market in Perpetuals)
        {
            _paidThrough.TryAdd(market.Value, now);
        }

        _loop = Task.Run(() => RunAsync(_stop.Token), CancellationToken.None);
        NotifyConnected();
        return Task.CompletedTask;
    }

    public override async Task DisconnectAsync(CancellationToken ct)
    {
        await _stop.CancelAsync();
        await _loop;
        await base.DisconnectAsync(ct);
    }

    public override async Task RequestAsync(RequestCommand command, CancellationToken ct)
    {
        try
        {
            long to = (command.End ?? Clock.Timestamp).ToMilliseconds(), from = (command.Start ?? Clock.Timestamp.Subtract(TimeSpan.FromDays(7))).ToMilliseconds();
            switch (command)
            {
                case RequestBars { CandleSeries.MarketKey: var key }:
                    SendResponse(command, typeof(Bar), await ReadingsAsync(key, from, to).WaitAsync(_patience * 4));
                    break;
                case RequestData request when request.DataType.Metadata?.GetValueOrDefault("market") is { } market:
                    MarketKey paid = MarketKey.Parse(market);
                    SendResponse(command, typeof(FundingRateUpdate), [.. (await _exchanges.FundingAsync(paid, from, to).WaitAsync(_patience * 4)).Select(p => Payment(paid, p.Time, p.Rate))]);
                    break;
                default:
                    SendErrorResponse(command, $"{command.GetType().Name} is not something this feed answers.");
                    break;
            }
        }
        catch (Exception e) when (e is HttpRequestException or TimeoutException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            Log.LogError(e, "History could not be fetched");
            SendErrorResponse(command, e.Message);
        }
    }

    private async Task<IReadOnlyList<IData>> ReadingsAsync(MarketKey reading, long from, long to)
    {
        switch (reading.Venue.Value)
        {
            case Markets.ClosesVenue:
                return [.. (await _exchanges.ClosesAsync(Markets.ClosedMarket(reading), (from / Slot * Slot) - Slot, to / Slot * Slot)).Select(c => (IData)Markets.Bar(reading, c.Time, c.High, c.Low, c.Close, c.Volume))];
            case Markets.OptionsVenue:
                return [.. (await _exchanges.DvolAsync(from, to)).Select(v => (IData)Markets.Bar(reading, v.Time, v.Value, v.Value, v.Value, 1m))];
            default:
                List<IData> days = [];
                for (long midnight = to / Markets.DayMilliseconds * Markets.DayMilliseconds; midnight >= from; midnight -= Markets.DayMilliseconds)
                {
                    if (await _exchanges.CrowdAsync(reading.Symbol.Value[..^4], midnight) is { } ratio)
                    {
                        days.Add(Markets.Bar(reading, midnight, ratio, ratio, ratio, 1m));
                    }
                }

                days.Reverse();
                return days;
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                long now = Clock.Timestamp.ToMilliseconds();
                long close = (now - Settling) / Slot * Slot, tenMinutes = (now - Settling) / 600_000L;
                if (close > _closedThrough)
                {
                    await PublishClosesAsync(close);
                    _closedThrough = close;
                    _fundingAsked = tenMinutes;
                }
                else if (tenMinutes > _fundingAsked)
                {
                    await PublishFundingAsync(1);
                    _fundingAsked = tenMinutes;
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // Whatever it was, nothing was marked as done, and the next round asks again from where the last good one ended.
                Log.LogWarning(e, "The feed could not be read and will be asked again");
            }
            catch (Exception)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(5), ct).ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    private async Task PublishFundingAsync(int tries)
    {
        long now = Clock.Timestamp.ToMilliseconds();
        List<FundingRateUpdate> payments = [];
        await EachAsync("payments", Perpetuals, tries, async market =>
        {
            foreach ((long time, decimal rate) in await _exchanges.FundingAsync(market, _paidThrough[market.Value] + 1, now))
            {
                lock (payments)
                {
                    payments.Add(Payment(market, time, rate));
                }
            }

            return true;
        });
        FundingRateUpdate[] made;
        lock (payments)
        {
            made = [.. payments];
        }

        foreach (FundingRateUpdate payment in made.OrderBy(p => p.EventTime.Value).ThenBy(p => p.MarketKey.Value, StringComparer.Ordinal))
        {
            HandleData(payment);
            _paidThrough[payment.MarketKey.Value] = Math.Max(_paidThrough[payment.MarketKey.Value], payment.EventTime.ToMilliseconds());
        }

        if (_config.StateFile is { } path)
        {
            StateFile.Write(path, _paidThrough);
        }
    }

    private async Task PublishClosesAsync(long close)
    {
        ConcurrentDictionary<(MarketKey, long), Bar> bars = new();
        void Add(MarketKey reading, long time, decimal high, decimal low, decimal last, decimal volume) => bars[(reading, time)] = Markets.Bar(reading, time, high, low, last, volume);
        await EachAsync("closed prices", Priced, 3, async market =>
        {
            foreach (Candle c in await _exchanges.ClosesAsync(market, _closedThrough, close))
            {
                Add(Markets.Closes(market), c.Time, c.High, c.Low, c.Close, c.Volume);
            }

            return bars.ContainsKey((Markets.Closes(market), close));
        });
        for (long midnight = close / Markets.DayMilliseconds * Markets.DayMilliseconds; midnight > _closedThrough; midnight -= Markets.DayMilliseconds)
        {
            long day = midnight;
            await EachAsync("account ratios", _config.Coins.Select(Markets.Crowd), 3, async reading =>
            {
                if (await _exchanges.CrowdAsync(reading.Symbol.Value[..^4], day) is { } ratio)
                {
                    Add(reading, day, ratio, ratio, ratio, 1m);
                }

                return bars.ContainsKey((reading, day));
            });
            await EachAsync("options readings", [Markets.Dvol], 1, async reading =>
            {
                foreach ((long time, decimal value) in await _exchanges.DvolAsync(day - Slot, day))
                {
                    Add(reading, time, value, value, value, 1m);
                }

                return bars.ContainsKey((reading, day));
            });
        }

        // Bitcoin's price goes last: the strategy takes it as the sign that everything else of this moment is in.
        MarketKey sign = Markets.Closes(Markets.Perpetual(Markets.Hub, "BTC"));
        if (!bars.ContainsKey((sign, close)))
        {
            throw new InvalidOperationException("Bitcoin's closed bar is not published yet.");
        }

        // Before a decision the payments have to be in. They are asked for only now, when the network is known to be there.
        await PublishFundingAsync(3);

        foreach (Bar bar in bars.Values.OrderBy(b => b.EventTime.Value).ThenBy(b => b.CandleSeries.MarketKey == sign).ThenBy(b => b.CandleSeries.MarketKey.Value, StringComparer.Ordinal))
        {
            HandleData(bar);
        }

        Log.LogInformation("Published {Bars} closed readings of {Close}", bars.Count, UnixNanos.FromMilliseconds(close));
    }

    // Asks for each market, and again for those that failed or had nothing yet. One that cannot be read never silences the rest,
    // and however slowly one answers, the others do not wait for it longer than this.
    private async Task EachAsync(string what, IEnumerable<MarketKey> markets, int tries, Func<MarketKey, Task<bool>> read)
    {
        MarketKey[] left = [.. markets];
        string reason = "nothing published yet";
        using CancellationTokenSource enough = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        enough.CancelAfter(_patience * 4);
        for (int attempt = 1; left.Length > 0 && attempt <= tries && !enough.IsCancellationRequested; attempt++)
        {
            if (attempt > 1)
            {
                await Task.Delay(_patience, _stop.Token);
            }

            ConcurrentBag<MarketKey> failed = [];
            await Parallel.ForEachAsync(left, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = _stop.Token }, async (market, _) =>
            {
                try
                {
                    if (!await read(market).WaitAsync(enough.Token))
                    {
                        failed.Add(market);
                    }
                }
                catch (Exception e) when (!_stop.IsCancellationRequested)
                {
                    reason = enough.IsCancellationRequested ? "no answer in time" : e.Message;
                    failed.Add(market);
                }
            });
            left = [.. failed];
        }

        if (left.Length > 0)
        {
            Log.LogWarning("No {What} of {Markets}: {Reason}", what, string.Join(' ', left.Select(m => $"{m.Venue}/{m.Symbol}").Order(StringComparer.Ordinal)), reason);
        }
    }

    private FundingRateUpdate Payment(MarketKey market, long time, decimal rate) => new(market, rate, null, UnixNanos.FromMilliseconds(time), Clock.Timestamp);
}

/// <summary>Small files that survive being cut off halfway: written beside the old one, then swapped in.</summary>
internal static class StateFile
{
    public static void Write<T>(string path, T state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(state));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
