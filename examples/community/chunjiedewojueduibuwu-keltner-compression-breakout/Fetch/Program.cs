using System.Security.Cryptography;
using System.Text;
using Bytex.Adapters.Binance;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

const string catalog = "./artifacts/keltner/catalog-2025";
if (Directory.Exists(catalog) && Directory.EnumerateFileSystemEntries(catalog).Any())
{
    throw new InvalidOperationException($"Refusing to append to {catalog}. Reuse the existing catalog or move it before fetching again.");
}

const BinanceAccountType account = BinanceAccountType.Spot;
using var http = new BinanceHttp(new BinanceDataClientConfig { AccountType = account });
var provider = new BinanceInstrumentProvider(http, account);
var market = BinanceVenue.ToMarketKey("BTCUSDT", account);
await provider.LoadAsync(market, CancellationToken.None);
var instrument = provider.Find(market) ?? throw new InvalidOperationException($"No instrument for {market}.");
var series = new CandleSeries(market, new SamplingRule(15, SamplingMethod.Minute, PriceType.Last));

var start = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
var end = start.AddYears(1);
var step = TimeSpan.FromMinutes(15);
var first = UnixNanos.FromDateTimeOffset(start) + step;
var last = UnixNanos.FromDateTimeOffset(end);
var bars = new SortedDictionary<UnixNanos, Bar>();
foreach (Bar bar in await BinanceHistory.FetchBarsAsync(http, instrument, series, start, end))
{
    // Binance filters by open time. Engine timestamps these bars at the next interval boundary.
    if (bar.EventTime < first || bar.EventTime > last)
    {
        continue;
    }

    if (bar.CandleSeries != series || bar.IsRevision || bar.CreatedTime != bar.EventTime)
    {
        throw new InvalidDataException($"Unexpected bar at {bar.EventTime}.");
    }

    if (!bars.TryAdd(bar.EventTime, bar) && bars[bar.EventTime] != bar)
    {
        throw new InvalidDataException($"Conflicting candles at {bar.EventTime}.");
    }
}

// Hash canonical rows so the dataset can be identified independently of Parquet segment names.
using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
UnixNanos expected = first;
foreach (Bar bar in bars.Values)
{
    if (bar.EventTime != expected)
    {
        throw new InvalidDataException($"Expected close {expected}, found {bar.EventTime}.");
    }

    string row = FormattableString.Invariant($"{bar.EventTime.Value},{bar.Open.Value:G29},{bar.High.Value:G29},{bar.Low.Value:G29},{bar.Close.Value:G29},{bar.Volume.Value:G29}\n");
    hash.AppendData(Encoding.UTF8.GetBytes(row));
    expected += step;
}

if (expected != last + step)
{
    throw new InvalidDataException($"Missing candles starting at {expected}.");
}

var archive = new MarketArchive(catalog);
await archive.WriteInstrumentsAsync([instrument]);
await archive.WriteBarsAsync(bars.Values);
Console.WriteLine($"{series} | {bars.Count} bars | {first} through {last} | {Path.GetFullPath(catalog)}");
Console.WriteLine($"OHLCV SHA-256 {Convert.ToHexString(hash.GetHashAndReset())}");
Console.WriteLine($"PriceIncrement={instrument.PriceIncrement} SizeIncrement={instrument.SizeIncrement}");
Console.WriteLine($"MinQuantity={instrument.MinQuantity?.ToString() ?? "unset"} MinNotional={instrument.MinNotional?.ToString() ?? "unset"}");
Console.WriteLine(FormattableString.Invariant($"MakerFee={instrument.MakerFee} TakerFee={instrument.TakerFee}"));
