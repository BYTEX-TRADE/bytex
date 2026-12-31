using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Community.FundingReversion.Prep;

/// <summary>Schema and contract assumptions for the pinned USD-M archives.</summary>
public static class Binance2025
{
    private const long _hourMs = 3_600_000;
    private const string _klineHeader = "open_time,open,high,low,close,volume,close_time,quote_volume,count,taker_buy_volume,taker_buy_quote_volume,ignore";
    private const string _fundingHeader = "calc_time,funding_interval_hours,last_funding_rate";

    public static CryptoPerpetual Contract { get; } = new(new InstrumentSpec
    {
        Id = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP"),
        RawSymbol = new Symbol("BTCUSDT"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currencies.BTC,
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 1,
        PriceIncrement = new Price(0.1m, 1),
        SizePrecision = 3,
        SizeIncrement = new Quantity(0.001m, 3),
        MinQuantity = new Quantity(0.001m, 3),
        MinNotional = new Money(100m, Currencies.USDT),
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
        // Fixed simulation inputs. The archives contain no account-specific risk brackets.
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
        MarginSource = MarginSource.Unrecorded,
    });

    public static CandleSeries Series { get; } = new(Contract.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    public static IEnumerable<Bar> Bars(TextReader csv, int month)
    {
        foreach ((long open, string[] fields) in Rows(csv, month, _klineHeader, 12, 1))
        {
            long close = Long(fields[6]);
            if (Long(fields[0]) != open || close != open + _hourMs - 1)
            {
                throw new InvalidDataException("Missing, duplicated or misaligned hourly kline.");
            }

            Price o = Tick(fields[1]);
            Price h = Tick(fields[2]);
            Price l = Tick(fields[3]);
            Price c = Tick(fields[4]);
            decimal volume = Number(fields[5]);
            if (l > o || l > c || h < o || h < c || volume < 0m || volume % Contract.SizeIncrement.Value != 0m)
            {
                throw new InvalidDataException("Invalid OHLC range or base volume.");
            }

            // The close is known at close_time, never at the beginning of the hour.
            UnixNanos time = UnixNanos.FromMilliseconds(close);
            yield return new Bar(Series, o, h, l, c, Contract.MakeQuantity(volume), time, time);
        }
    }

    public static IEnumerable<FundingRateUpdate> Funding(TextReader csv, int month)
    {
        foreach ((long slot, string[] fields) in Rows(csv, month, _fundingHeader, 3, 8))
        {
            long calc = Long(fields[0]);
            decimal rate = Number(fields[2]);
            if (calc < slot || calc >= slot + _hourMs || fields[1] != "8" || rate is < -1m or > 1m)
            {
                throw new InvalidDataException("Unexpected funding interval, calculation time or rate.");
            }

            // Keep the exchange's millisecond offsets and the signed rate per settlement.
            UnixNanos time = UnixNanos.FromMilliseconds(calc);
            yield return new FundingRateUpdate(Contract.Id, rate, null, time, time);
        }
    }

    private static IEnumerable<(long, string[])> Rows(TextReader csv, int month, string header, int columns, int hours)
    {
        if (csv.ReadLine() != header)
        {
            throw new InvalidDataException($"Expected CSV header '{header}'.");
        }

        var start = new DateTimeOffset(2025, month, 1, 0, 0, 0, TimeSpan.Zero);
        long end = start.AddMonths(1).ToUnixTimeMilliseconds();
        for (long slot = start.ToUnixTimeMilliseconds(); slot < end; slot += hours * _hourMs)
        {
            if (csv.ReadLine()?.Split(',') is not { } fields || fields.Length != columns)
            {
                throw new InvalidDataException("Truncated month or malformed CSV row.");
            }

            yield return (slot, fields);
        }

        if (csv.ReadLine() is not null)
        {
            throw new InvalidDataException("Extra rows after the last interval of the month.");
        }
    }

    private static Price Tick(string field)
    {
        decimal value = Number(field);
        if (value <= 0m || value % Contract.PriceIncrement.Value != 0m)
        {
            throw new InvalidDataException($"Invalid BTCUSDT price '{field}'.");
        }

        return Contract.MakePrice(value);
    }

    private static long Long(string field) => long.Parse(field, NumberStyles.None, CultureInfo.InvariantCulture);

    private static decimal Number(string field) => decimal.Parse(field,
        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture);
}
