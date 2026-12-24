using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Penguinpecker.Dejavu;

/// <summary>One closed 8-hour bar, stamped with the moment it closed.</summary>
public sealed record Candle(long Time, decimal High, decimal Low, decimal Close, decimal Volume, decimal Turnover);

/// <summary>What the markets are called, and the readings that travel beside them.</summary>
public static class Markets
{
    public const long SlotMilliseconds = 8 * 3_600_000L;
    public const long DayMilliseconds = 3 * SlotMilliseconds;
    public const string Hub = "BINANCE";

    /// <summary>Venues nobody can trade on. They carry closed prices, the account ratio and DVOL as candles, so a backtest and
    /// a live node hand the strategy the same readings in the same order.</summary>
    public const string ClosesVenue = "CLOSES";

    public const string CrowdVenue = "CROWD";
    public const string OptionsVenue = "DERIBIT";

    public static readonly MarketKey Dvol = Key(OptionsVenue, "BTC-DVOL");

    public static MarketKey Spot(string coin) => Key(Hub, coin + "USDT");

    /// <summary>The perpetual of a coin, by the name each exchange gives it.</summary>
    public static MarketKey Perpetual(string venue, string coin) => Key(venue, venue switch
    {
        "HYPERLIQUID" => coin + "-PERP",
        "KUCOIN" when coin == "BTC" => "XBTUSDT-PERP",
        _ => coin + "USDT-PERP",
    });

    public static MarketKey Crowd(string coin) => Key(CrowdVenue, coin + "USDT");

    /// <summary>Where the closed prices of a market are published.</summary>
    public static MarketKey Closes(MarketKey market) => Key(ClosesVenue, $"{market.Venue}.{market.Symbol}");

    /// <summary>The market whose closed prices these are.</summary>
    public static MarketKey ClosedMarket(MarketKey closes)
    {
        string[] parts = closes.Symbol.Value.Split('.', 2);
        return Key(parts[0], parts[1]);
    }

    public static CandleSeries Series(MarketKey market) =>
        CandleSeries.Parse($"bx-candle:v2/X/Y/{(market.Venue.Value == ClosesVenue ? "hour/8" : "day/1")}/last/provider") with { MarketKey = market };

    public static bool IsPerpetual(MarketKey market) => market.Symbol.Value.EndsWith("-PERP", StringComparison.Ordinal);

    public static bool IsReading(MarketKey market) => market.Venue.Value is ClosesVenue or CrowdVenue or OptionsVenue;

    public static MarketKey Key(string venue, string symbol) => new(new Symbol(symbol), new Venue(venue));

    /// <summary>A reading as the engine wants to meet it: an instrument nobody trades.</summary>
    public static Instrument Reading(MarketKey market) => new CryptoPerpetual(new InstrumentSpec
    {
        Id = market,
        RawSymbol = market.Symbol,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currencies.BTC,
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 12,
        PriceIncrement = new Price(0.000000000001m, 12),
        SizePrecision = 6,
        SizeIncrement = new Quantity(0.000001m, 6),
    });

    public static Bar Bar(MarketKey reading, long time, decimal high, decimal low, decimal close, decimal volume) => new(
        Series(reading), At(close), At(Math.Max(high, close)), At(Math.Min(low, close)), At(close), new Quantity(decimal.Round(volume, 6), 6),
        UnixNanos.FromMilliseconds(time), UnixNanos.FromMilliseconds(time));

    /// <summary>The crowd reading of a day: the usual ratio of the accounts that are long to those that are short.</summary>
    public static decimal? CrowdReading(IEnumerable<decimal> ratios)
    {
        double[] logs = [.. ratios.Where(r => r > 0m).Select(r => Math.Log((double)r))];
        return logs.Length < 12 ? null : Math.Round((decimal)Math.Exp(logs.Average()), 4);
    }

    private static Price At(decimal value) => new(decimal.Round(value, 12), 12);
}

/// <summary>
/// The exchanges' public interfaces, asked the same way by the program that builds the backtest's data and by the live feed.
/// </summary>
/// <param name="ask">Fetches an address, with a body to post or none, and returns the answer or throws.</param>
public sealed class Exchanges(Func<string, string?, Task<string>> ask)
{
    private const long Slot = Markets.SlotMilliseconds;

    /// <summary>Every bar that opened at or after one moment and closed by another.</summary>
    public async Task<List<Candle>> ClosesAsync(MarketKey market, long openedFrom, long closedBy)
    {
        string symbol = Symbol(market);
        List<Candle> candles = [];
        switch (market.Venue.Value)
        {
            case Markets.Hub:
                string host = Markets.IsPerpetual(market) ? "https://fapi.binance.com/fapi/v1" : "https://data-api.binance.vision/api/v3";
                for (long at = openedFrom; at < closedBy; at += 900 * Slot)
                {
                    using JsonDocument page = await JsonAsync($"{host}/klines?symbol={Uri.EscapeDataString(symbol)}&interval=8h&startTime={at}&endTime={Math.Min(closedBy, at + (900 * Slot)) - 1}&limit={Math.Clamp((closedBy - at) / Slot, 1, 1000)}"); // a short page costs a fifth of a long one
                    candles.AddRange(page.RootElement.EnumerateArray().Select(k => new Candle(k[0].GetInt64() + Slot, Text(k[2]), Text(k[3]), Text(k[4]), Text(k[5]), Text(k[7]))));
                }

                break;
            case "BYBIT":
                // This exchange has no 8-hour bars, so two of its 4-hour ones make each.
                List<Candle> halves = [];
                for (long at = openedFrom; at < closedBy; at += 900 * Slot / 2)
                {
                    using JsonDocument page = await JsonAsync($"https://api.bybit.com/v5/market/kline?category=linear&symbol={symbol}&interval=240&start={at}&end={Math.Min(closedBy, at + (900 * Slot / 2)) - 1}&limit=1000");
                    halves.AddRange(page.RootElement.GetProperty("result").GetProperty("list").EnumerateArray().Select(k => new Candle(long.Parse(k[0].GetString()!, CultureInfo.InvariantCulture) + (Slot / 2), Text(k[2]), Text(k[3]), Text(k[4]), Text(k[5]), Text(k[6]))));
                }

                candles.AddRange(halves.GroupBy(h => (h.Time + Slot - 1) / Slot).Where(g => g.Count() == 2).Select(g => new Candle(g.Key * Slot, g.Max(h => h.High), g.Min(h => h.Low), g.MaxBy(h => h.Time)!.Close, g.Sum(h => h.Volume), g.Sum(h => h.Turnover))));
                break;
            case "KUCOIN":
                using (JsonDocument about = await JsonAsync($"https://api-futures.kucoin.com/api/v1/contracts/{symbol}"))
                {
                    decimal size = about.RootElement.GetProperty("data").GetProperty("multiplier").GetDecimal();
                    for (long at = openedFrom; at < closedBy; at += 90 * Slot)
                    {
                        using JsonDocument page = await JsonAsync($"https://api-futures.kucoin.com/api/v1/kline/query?symbol={symbol}&granularity=480&from={at}&to={Math.Min(closedBy, at + (90 * Slot)) - 1}");
                        candles.AddRange(page.RootElement.GetProperty("data").EnumerateArray().Select(k => new Candle(k[0].GetInt64() + Slot, k[2].GetDecimal(), k[3].GetDecimal(), k[4].GetDecimal(), k[5].GetDecimal() * size, k[5].GetDecimal() * size * k[4].GetDecimal())));
                    }
                }

                break;
            case "HYPERLIQUID":
                using (JsonDocument page = await HyperliquidAsync(new { type = "candleSnapshot", req = new { coin = symbol, interval = "8h", startTime = openedFrom, endTime = closedBy - 1 } }))
                {
                    candles.AddRange(page.RootElement.EnumerateArray().Select(k => new Candle(k.GetProperty("t").GetInt64() + Slot, Text(k.GetProperty("h")), Text(k.GetProperty("l")), Text(k.GetProperty("c")), Text(k.GetProperty("v")), Text(k.GetProperty("v")) * Text(k.GetProperty("c")))));
                }

                break;
            default:
                throw new ArgumentException($"No prices are known for {market}.", nameof(market));
        }

        // A bar with no volume is a market that was closed, and a bar that ends later than asked is still being made.
        return [.. candles.Where(c => c.Volume > 0m && c.Time > openedFrom && c.Time <= closedBy).DistinctBy(c => c.Time).OrderBy(c => c.Time)];
    }

    /// <summary>Funding that was really paid between two moments. The rate an exchange streams is a forecast; this is not.</summary>
    public async Task<List<(long Time, decimal Rate)>> FundingAsync(MarketKey market, long from, long to)
    {
        string symbol = Symbol(market);
        List<(long Time, decimal Rate)> paid = [];
        switch (market.Venue.Value)
        {
            case Markets.Hub:
                for (long at = from; at <= to;)
                {
                    using JsonDocument page = await JsonAsync($"https://fapi.binance.com/fapi/v1/fundingRate?symbol={Uri.EscapeDataString(symbol)}&startTime={at}&endTime={to}&limit=1000");
                    List<(long Time, decimal Rate)> got = [.. page.RootElement.EnumerateArray().Select(f => (f.GetProperty("fundingTime").GetInt64(), Text(f.GetProperty("fundingRate"))))];
                    paid.AddRange(got);
                    if (got.Count < 1000)
                    {
                        break;
                    }

                    at = got.Max(g => g.Time) + 1;
                }

                break;
            case "BYBIT":
                for (long end = to; end > from;)
                {
                    using JsonDocument page = await JsonAsync($"https://api.bybit.com/v5/market/funding/history?category=linear&symbol={symbol}&endTime={end}&limit=200");
                    List<(long Time, decimal Rate)> got = [.. page.RootElement.GetProperty("result").GetProperty("list").EnumerateArray().Select(f => (long.Parse(f.GetProperty("fundingRateTimestamp").GetString()!, CultureInfo.InvariantCulture), Text(f.GetProperty("fundingRate"))))];
                    if (got.Count == 0)
                    {
                        break;
                    }

                    paid.AddRange(got);
                    end = got.Min(g => g.Time) - 1;
                }

                break;
            case "KUCOIN":
                for (long at = from; at < to; at += 90 * Slot)
                {
                    using JsonDocument page = await JsonAsync($"https://api-futures.kucoin.com/api/v1/contract/funding-rates?symbol={symbol}&from={at}&to={Math.Min(to, at + (90 * Slot)) - 1}");
                    if (page.RootElement.GetProperty("data") is { ValueKind: JsonValueKind.Array } rows)
                    {
                        paid.AddRange(rows.EnumerateArray().Select(f => (f.GetProperty("timepoint").GetInt64(), f.GetProperty("fundingRate").GetDecimal())));
                    }
                }

                break;
            case "HYPERLIQUID":
                for (long at = from; at < to;)
                {
                    using JsonDocument page = await HyperliquidAsync(new { type = "fundingHistory", coin = symbol, startTime = at, endTime = to });
                    List<(long Time, decimal Rate)> got = [.. page.RootElement.EnumerateArray().Select(f => (f.GetProperty("time").GetInt64(), Text(f.GetProperty("fundingRate"))))];
                    paid.AddRange(got);
                    if (got.Count == 0)
                    {
                        break;
                    }

                    at = got[^1].Time + 1;
                }

                break;
            default:
                throw new ArgumentException($"No funding is known for {market}.", nameof(market));
        }

        return [.. paid.Where(p => p.Time >= from && p.Time <= to).DistinctBy(p => p.Time).OrderBy(p => p.Time)];
    }

    /// <summary>The crowd reading published at a midnight: the eight hours before it. The exchange keeps thirty days.</summary>
    public async Task<decimal?> CrowdAsync(string coin, long midnight)
    {
        using JsonDocument page = await JsonAsync($"https://fapi.binance.com/futures/data/globalLongShortAccountRatio?symbol={Uri.EscapeDataString(coin)}USDT&period=5m&startTime={midnight - Slot}&endTime={midnight - 1}&limit=200");
        return Markets.CrowdReading(page.RootElement.EnumerateArray().Where(r => r.GetProperty("timestamp").GetInt64() is long t && t >= midnight - Slot && t < midnight).Select(r => Text(r.GetProperty("longShortRatio"))));
    }

    /// <summary>Deribit's DVOL index at every midnight in between: what options cost, as a yearly volatility in percent.</summary>
    public async Task<List<(long Time, decimal Value)>> DvolAsync(long from, long to)
    {
        List<(long, decimal)> values = [];
        for (long at = from; at < to; at += 900 * Slot)
        {
            using JsonDocument page = await JsonAsync($"https://www.deribit.com/api/v2/public/get_volatility_index_data?currency=BTC&start_timestamp={at}&end_timestamp={Math.Min(to, at + (900 * Slot))}&resolution=43200");
            values.AddRange(page.RootElement.GetProperty("result").GetProperty("data").EnumerateArray()
                .Select(k => (k[0].GetInt64() + 43_200_000L, k[4].GetDecimal()))
                .Where(k => k.Item1 % Markets.DayMilliseconds == 0 && k.Item1 >= from && k.Item1 <= to));
        }

        return [.. values.DistinctBy(v => v.Item1)];
    }

    /// <summary>The coins whose perpetuals can be traded on Binance right now.</summary>
    public async Task<HashSet<string>> ListedAsync()
    {
        using JsonDocument info = await JsonAsync("https://fapi.binance.com/fapi/v1/exchangeInfo");
        return [.. info.RootElement.GetProperty("symbols").EnumerateArray()
            .Where(s => s.GetProperty("quoteAsset").GetString() == "USDT" && s.GetProperty("contractType").GetString() == "PERPETUAL" && s.GetProperty("status").GetString() == "TRADING")
            .Select(s => s.GetProperty("symbol").GetString()![..^4])];
    }

    /// <summary>The coins whose perpetuals traded the most in the thirty days before a moment, among those ninety days old.</summary>
    public async Task<string[]> MostTradedAsync(long moment, int count)
    {
        using JsonDocument info = await JsonAsync("https://fapi.binance.com/fapi/v1/exchangeInfo");
        string[] listed = [.. info.RootElement.GetProperty("symbols").EnumerateArray()
            .Where(s => s.GetProperty("quoteAsset").GetString() == "USDT" && s.GetProperty("contractType").GetString() == "PERPETUAL" && s.GetProperty("onboardDate").GetInt64() <= moment - (89 * Markets.DayMilliseconds))
            .Select(s => s.GetProperty("symbol").GetString()![..^4]).Where(c => !NotCoins.Contains(c))];
        List<(string, decimal)> ranked = [];
        await Parallel.ForEachAsync(listed, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (coin, _) =>
        {
            try
            {
                if (TypicalVolume(await ClosesAsync(Markets.Perpetual(Markets.Hub, coin), moment - (30 * Markets.DayMilliseconds), moment), moment) is { } volume)
                {
                    lock (ranked)
                    {
                        ranked.Add((coin, volume));
                    }
                }
            }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.BadRequest)
            {
                // Listed, but the exchange has no prices to give for it.
            }
        });
        return Top(ranked, count);
    }

    public static string[] Top(IEnumerable<(string Coin, decimal Volume)> ranked, int count) =>
        [.. ranked.OrderByDescending(r => r.Volume).ThenBy(r => r.Coin, StringComparer.Ordinal).Take(count).Select(r => r.Coin)];

    /// <summary>The middle day's turnover of the thirty before a moment, or nothing for a market that was mostly shut.</summary>
    public static decimal? TypicalVolume(IEnumerable<Candle> candles, long moment)
    {
        decimal[] days = new decimal[30];
        long last = 0;
        foreach (Candle candle in candles.Where(c => c.Time <= moment))
        {
            last = Math.Max(last, candle.Time);
            long ago = (moment - candle.Time) / Markets.DayMilliseconds;
            if (ago < 30)
            {
                days[ago] += candle.Turnover;
            }
        }

        decimal[] traded = [.. days.Where(d => d > 0m).Order()];
        return last > moment - Markets.DayMilliseconds && traded.Length >= 25 ? traded[traded.Length / 2] : null;
    }

    /// <summary>Stocks, commodities, gold tokens and index contracts Binance lists beside its coins. Left out by name.</summary>
    public static readonly HashSet<string> NotCoins = [.. ("AAOI AAPL AMD BLUEBIRD BTCDOM BZ CBRS CL COIN CRCL DEFI DRAM EWY FOOTBALL GOOGL HOOD INTC KORU LITE META MRVL MSTR MU MUU "
        + "MVLL NATGAS NBIS NVDA PAXG PLTR QQQ SAMSUNG SKHYNIX SKHY SNDK SNXX SOXL SOXS SPCX SPY TQQQ TSLA USDC XAG XAU XAUT").Split(' ')];

    private static string Symbol(MarketKey market)
    {
        string name = market.Symbol.Value.Replace("-PERP", "", StringComparison.Ordinal);
        return market.Venue.Value == "KUCOIN" ? name + "M" : name;
    }

    // Bybit and KuCoin report being asked too often inside an answer that otherwise looks like a success.
    private async Task<JsonDocument> JsonAsync(string url) => Checked(await ask(url, null));

    private async Task<JsonDocument> HyperliquidAsync(object body) => Checked(await ask("https://api.hyperliquid.xyz/info", JsonSerializer.Serialize(body)));

    private static JsonDocument Checked(string text) => Refuses(text) ? throw new HttpRequestException(text[..Math.Min(200, text.Length)]) : JsonDocument.Parse(text);

    public static bool Refuses(string text) => System.Text.RegularExpressions.Regex.IsMatch(text[..Math.Min(300, text.Length)], "\"retCode\":[1-9]|\"code\":\"(?!200000)");

    private static decimal Text(JsonElement value) => decimal.Parse(value.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture);
}

/// <summary>Asks a public address until it answers: exchanges are busy, limit what they may be asked, and drop connections.</summary>
/// <remarks>A download that is worth nothing unless it is whole asks patiently: it waits out a ban, and an exchange that is away.</remarks>
public sealed class Asker(HttpClient http, TimeSpan pause, CancellationToken stop, bool patient = false)
{
    // Hyperliquid counts what it is asked, so it is asked one thing at a time.
    private readonly SemaphoreSlim _posting = new(1);

    // An exchange that says "too many" bans whoever goes on asking, so when one does, every question to it waits.
    private readonly ConcurrentDictionary<string, DateTimeOffset> _quietUntil = new();

    // And none is asked more than ten times a second to begin with.
    private readonly ConcurrentDictionary<string, DateTimeOffset> _nextTurn = new();

    // One that did not answer twice running is not waited for by every question in turn.
    private readonly ConcurrentDictionary<string, DateTimeOffset> _downUntil = new();
    private readonly ConcurrentDictionary<string, int> _unanswered = new();

    public async Task<string> AskAsync(string url, string? body)
    {
        string host = new Uri(url).Host;
        for (int attempt = 1; ; attempt++)
        {
            await TurnAsync(host);
            if (body is not null)
            {
                await _posting.WaitAsync(stop);
            }

            try
            {
                if (_downUntil.TryGetValue(host, out DateTimeOffset down) && down > DateTimeOffset.UtcNow)
                {
                    throw new HttpRequestException($"{host} does not answer", null, HttpStatusCode.NotFound);
                }

                using HttpResponseMessage response = body is null ? await http.GetAsync(url, stop) : await http.PostAsync(url, new StringContent(body, Encoding.UTF8, "application/json"), stop);
                _unanswered[host] = 0;
                return await AnswerAsync(response);
            }
            catch (Exception e) when (!stop.IsCancellationRequested && e is TaskCanceledException or HttpRequestException { StatusCode: null })
            {
                if (patient ? attempt >= 7 : _unanswered.AddOrUpdate(host, 1, (_, times) => times + 1) >= 2)
                {
                    _downUntil[host] = DateTimeOffset.UtcNow + (pause * 15);
                    throw new HttpRequestException($"{host} does not answer", e);
                }
            }
            catch (HttpRequestException e) when (attempt < 7 && e.StatusCode is not HttpStatusCode.BadRequest and not HttpStatusCode.NotFound)
            {
            }
            finally
            {
                if (body is not null)
                {
                    _posting.Release();
                }
            }

            await Task.Delay(pause * attempt, stop);
        }
    }

    // Many questions can be waiting for their turn when an exchange says stop, so that is looked at again when the turn comes.
    private async Task TurnAsync(string host)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset turn = _nextTurn.AddOrUpdate(host, now, (_, last) => last + (pause / 20) > now ? last + (pause / 20) : now);
        if (turn > now)
        {
            await Task.Delay(turn - now, stop);
        }

        while (_quietUntil.TryGetValue(host, out DateTimeOffset until) && until > DateTimeOffset.UtcNow)
        {
            if (!patient && until - DateTimeOffset.UtcNow > pause * 30)
            {
                throw new HttpRequestException($"{host} wants to be left alone until {until:u}");
            }

            await Task.Delay(until - DateTimeOffset.UtcNow + (pause * Random.Shared.NextDouble() * 5), stop);
        }
    }

    private async Task<string> AnswerAsync(HttpResponseMessage response)
    {
        string text = await response.Content.ReadAsStringAsync(stop);
        bool refused = response.IsSuccessStatusCode && Exchanges.Refuses(text);
        if ((refused || response.StatusCode is HttpStatusCode.TooManyRequests or (HttpStatusCode)418) && response.RequestMessage?.RequestUri?.Host is { } host)
        {
            _quietUntil[host] = DateTimeOffset.UtcNow + (response.Headers.RetryAfter?.Delta ?? (pause * 10));
        }

        return response.IsSuccessStatusCode && !refused
            ? text
            : throw new HttpRequestException($"{response.RequestMessage?.RequestUri} answered {(int)response.StatusCode}: {text[..Math.Min(160, text.Length)]}", null, response.IsSuccessStatusCode ? HttpStatusCode.TooManyRequests : response.StatusCode);
    }
}
