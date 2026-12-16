// SPDX-License-Identifier: Apache-2.0
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Slx202.BybitCarry.Verification;

internal static class BybitData
{
    private const long Start = 1704067200000, End = 1767225600000, Hour = 3600000;
    private static readonly CandleSeries _series = CandleSeries.Parse("bx-candle:v2/BYBIT/BTCUSDT-PERP/hour/1/last/provider");

    // Freeze the contract assumptions so changes to the current instruments page cannot change the replay.
    private static CryptoPerpetual Contract() => new(new InstrumentSpec
    {
        Id = _series.MarketKey,
        RawSymbol = new Symbol("BTCUSDT"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currency.FromCode("BTC"),
        QuoteCurrency = Currency.FromCode("USDT"),
        PricePrecision = 1,
        SizePrecision = 3,
        PriceIncrement = new Price(0.1m, 1),
        SizeIncrement = new Quantity(0.001m, 3),
        MinQuantity = new Quantity(0.001m, 3),
        MaxQuantity = new Quantity(150m, 3),
        MinNotional = new Money(5m, Currency.FromCode("USDT")),
        MakerFee = 0.0002m,
        TakerFee = 0.00055m,
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
        EventTime = UnixNanos.FromMilliseconds(Start),
        CreatedTime = UnixNanos.FromMilliseconds(Start),
    });

    public static async Task FetchAsync(string path)
    {
        if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
        {
            throw new IOException($"Expected an empty catalog at {path}.");
        }

        using HttpClient client = new() { BaseAddress = new Uri("https://api.bybit.com/v5/market/") };
        List<Bar> bars = [];
        List<FundingRateUpdate> rates = [];
        await ReadPagesAsync(client, "kline", Hour, 1000, (row, time) =>
        {
            if (long.Parse(row[0].GetString()!, CultureInfo.InvariantCulture) != time)
            {
                throw new InvalidDataException($"Unexpected kline at {time}.");
            }

            UnixNanos close = UnixNanos.FromMilliseconds(time + Hour);
            Price PriceAt(int i) => new(Number(row[i], 1), 1);
            bars.Add(new Bar(_series, PriceAt(1), PriceAt(2), PriceAt(3), PriceAt(4),
                new Quantity(Number(row[5], 3), 3), close, close));
        });
        await ReadPagesAsync(client, "funding/history", 8 * Hour, 200, (row, time) =>
        {
            if (row.GetProperty("symbol").GetString() != "BTCUSDT" ||
                long.Parse(row.GetProperty("fundingRateTimestamp").GetString()!, CultureInfo.InvariantCulture) != time)
            {
                throw new InvalidDataException($"Unexpected settlement at {time}.");
            }

            UnixNanos at = UnixNanos.FromMilliseconds(time);
            rates.Add(new FundingRateUpdate(_series.MarketKey, Number(row.GetProperty("fundingRate"), 8),
                UnixNanos.FromMilliseconds(time + 8 * Hour), at, at));
        });

        Check("bars", bars.Select(b => FormattableString.Invariant(
            $"{b.EventTime.Value / 1000000},{b.Open.Value:F1},{b.High.Value:F1},{b.Low.Value:F1},{b.Close.Value:F1},{b.Volume.Value:F3}")),
            "7aa106e616b549d88ca7c4868cce5f9e44f6abc23eace50b42a8c011fb6ac464");
        Check("funding", rates.Select(r => FormattableString.Invariant(
            $"{r.EventTime.Value / 1000000},{r.Rate:F8}")),
            "461e3ab3ce6c2aff050cc5a25b421167336976a22cc871a64be7b92bd29832c6");

        MarketArchive archive = new(path);
        await archive.WriteInstrumentsAsync([Contract()]);
        await archive.WriteBarsAsync(bars);
        await archive.WriteFundingRatesAsync(rates);
        if (!bars.SequenceEqual(await archive.BarsAsync(_series)) ||
            !rates.SequenceEqual(await archive.FundingRatesAsync(_series.MarketKey)))
        {
            throw new InvalidDataException("Parquet round trip failed.");
        }

        Console.WriteLine($"Verified {bars.Count} hourly bars and {rates.Count} settlements.");
    }

    private static decimal Number(JsonElement value, int scale)
    {
        decimal number = decimal.Parse(value.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture);
        return decimal.Round(number, scale) == number ? number :
            throw new InvalidDataException($"Unexpected precision for {value}.");
    }

    private static async Task ReadPagesAsync(HttpClient client, string endpoint, long step, int limit, Action<JsonElement, long> read)
    {
        for (long start = Start; start < End; start += limit * step)
        {
            long until = Math.Min(End, start + limit * step);
            string query = endpoint == "kline"
                ? $"interval=60&start={start}&end={until - 1}"
                : $"startTime={start}&endTime={until - 1}";
            string url = $"{endpoint}?category=linear&symbol=BTCUSDT&{query}&limit={limit}";
            using JsonDocument page = JsonDocument.Parse(await client.GetByteArrayAsync(url));
            JsonElement root = page.RootElement;
            if (root.GetProperty("retCode").GetInt32() != 0)
            {
                throw new InvalidDataException($"{url} returned {root.GetProperty("retMsg")}.");
            }

            JsonElement result = root.GetProperty("result");
            JsonElement rows = result.GetProperty("list");
            if (result.GetProperty("category").GetString() != "linear" ||
                (endpoint == "kline" && result.GetProperty("symbol").GetString() != "BTCUSDT") ||
                rows.GetArrayLength() != (until - start) / step)
            {
                throw new InvalidDataException($"Wrong market or incomplete response for {url}.");
            }

            for (int i = 0; i < rows.GetArrayLength(); i++)
            {
                read(rows[rows.GetArrayLength() - 1 - i], start + i * step);
            }
        }
    }

    private static void Check(string name, IEnumerable<string> rows, string expected)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(string.Join('\n', rows) + "\n");
        string digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Console.WriteLine($"{name} SHA-256 {digest}");
        if (digest != expected)
        {
            throw new InvalidDataException($"Unexpected {name} checksum.");
        }
    }
}
