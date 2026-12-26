using System.Security.Cryptography;
using System.Text;
using Bytex.Adapters.Binance;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

const string catalog = "./artifacts/funding/catalog-2025";
if (Directory.Exists(catalog) && Directory.EnumerateFileSystemEntries(catalog).Any())
{
    throw new InvalidOperationException($"Refusing to append to {catalog}. Reuse it or move it before fetching again.");
}

const BinanceAccountType account = BinanceAccountType.UsdMFutures;
using var http = new BinanceHttp(new BinanceDataClientConfig { AccountType = account });
var provider = new BinanceInstrumentProvider(http, account);
var market = BinanceVenue.ToMarketKey("BTCUSDT", account);
await provider.LoadAsync(market, CancellationToken.None);
var instrument = provider.Find(market) ?? throw new InvalidOperationException($"No instrument for {market}.");
var series = new CandleSeries(market, new SamplingRule(15, SamplingMethod.Minute, PriceType.Last));
var start = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
var end = start.AddYears(1);
UnixNanos first = UnixNanos.FromDateTimeOffset(start);
UnixNanos limit = UnixNanos.FromDateTimeOffset(end);

// Binance filters klines by open, while the archive stores their exclusive close.
var bars = new SortedDictionary<UnixNanos, Bar>();
foreach (Bar bar in await BinanceHistory.FetchBarsAsync(http, instrument, series, start, end))
{
    if (bar.EventTime <= first || bar.EventTime > limit)
    {
        continue;
    }

    if (bar.CandleSeries != series || bar.CreatedTime != bar.EventTime || bar.IsRevision
        || bar.Low.Value <= 0m || bar.Low.Value > Math.Min(bar.Open.Value, bar.Close.Value)
        || bar.High.Value < Math.Max(bar.Open.Value, bar.Close.Value))
    {
        throw new InvalidDataException($"Invalid candle at {bar.EventTime}.");
    }

    if (!bars.TryAdd(bar.EventTime, bar) && bars[bar.EventTime] != bar)
    {
        throw new InvalidDataException($"Conflicting candles at {bar.EventTime}.");
    }
}

using var barHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
UnixNanos expected = first;
foreach (Bar bar in bars.Values)
{
    expected += series.Spec.Interval;
    if (bar.EventTime != expected)
    {
        throw new InvalidDataException($"Expected close {expected}, found {bar.EventTime}.");
    }

    string row = FormattableString.Invariant($"{bar.EventTime.ToMilliseconds()},{bar.Open.Value:G29},{bar.High.Value:G29},{bar.Low.Value:G29},{bar.Close.Value:G29},{bar.Volume.Value:G29}\n");
    barHash.AppendData(Encoding.UTF8.GetBytes(row));
}

if (expected != limit)
{
    throw new InvalidDataException($"Incomplete 2025 candle history. Last close was {expected}.");
}

// Use the slot only for validation and ordering. Keep the exchange timestamps on every row.
const long slotLength = 8L * UnixNanos.NanosPerHour;
var funding = new SortedDictionary<long, FundingRateUpdate>();
foreach (FundingRateUpdate update in await BinanceHistory.FetchFundingRatesAsync(http, market, start, end))
{
    if (update.EventTime < first || update.EventTime >= limit)
    {
        continue;
    }

    long elapsed = update.EventTime.Value - first.Value;
    long slot = elapsed / slotLength;
    if (update.MarketKey != market || update.CreatedTime != update.EventTime
        || elapsed % slotLength >= UnixNanos.NanosPerMinute)
    {
        throw new InvalidDataException($"Unexpected settlement at {update.EventTime} in slot {slot}.");
    }

    if (!funding.TryAdd(slot, update) && funding[slot] != update)
    {
        throw new InvalidDataException($"Multiple distinct funding events in slot {slot}.");
    }
}

using var fundingHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
long slots = (limit.Value - first.Value) / slotLength;
for (long slot = 0; slot < slots; slot++)
{
    if (!funding.TryGetValue(slot, out var update))
    {
        throw new InvalidDataException($"Missing settlement for {first.AddNanos(slot * slotLength)}.");
    }

    string row = FormattableString.Invariant($"{update.EventTime.ToMilliseconds()},{update.Rate:G29}\n");
    fundingHash.AppendData(Encoding.UTF8.GetBytes(row));
}

var archive = new MarketArchive(catalog);
await archive.WriteInstrumentsAsync([instrument]);
await archive.WriteBarsAsync(bars.Values);
await archive.WriteFundingRatesAsync(funding.Values);
Console.WriteLine($"{series} | {bars.Count} bars | {funding.Count} settlements | {Path.GetFullPath(catalog)}");
Console.WriteLine($"OHLCV SHA-256 {Convert.ToHexString(barHash.GetHashAndReset())}");
Console.WriteLine($"Funding SHA-256 {Convert.ToHexString(fundingHash.GetHashAndReset())}");
Console.WriteLine($"PriceIncrement={instrument.PriceIncrement} SizeIncrement={instrument.SizeIncrement} Multiplier={instrument.Multiplier}");
Console.WriteLine($"MinQuantity={instrument.MinQuantity?.ToString() ?? "unset"} MaxQuantity={instrument.MaxQuantity?.ToString() ?? "unset"}");
Console.WriteLine($"MinNotional={instrument.MinNotional?.ToString() ?? "unset"} MaxNotional={instrument.MaxNotional?.ToString() ?? "unset"}");
Console.WriteLine(FormattableString.Invariant($"MakerFee={instrument.MakerFee} TakerFee={instrument.TakerFee} MarginInit={instrument.MarginInit} MarginMaint={instrument.MarginMaint}"));
