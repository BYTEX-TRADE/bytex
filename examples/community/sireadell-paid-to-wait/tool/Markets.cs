using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Sireadell.PaidToWait.Tool;

/// <summary>The coins, their spot markets, their coin-margined futures, and the time arithmetic of the archive.</summary>
public static class Markets
{
    public const long Hour = 3_600_000_000_000L;
    public const long Day = 24L * Hour;

    public static readonly string[] Main = ["BTC", "ETH"];

    /// <summary>The other coins that had quarterly futures through the whole development period.</summary>
    public static readonly string[] Thin = ["BNB", "XRP", "ADA", "LINK", "BCH", "DOT", "LTC"];

    public static readonly Venue Venue = new("BINANCE");

    public static MarketKey SpotKey(string code) => new(new Symbol(code + "USDT"), Venue);

    public static MarketKey PerpKey(string code) => new(new Symbol(code + "USD_PERP"), Venue);

    public static MarketKey FutureKey(string code, DateOnly delivery) =>
        new(new Symbol(string.Create(CultureInfo.InvariantCulture, $"{code}USD_{delivery:yyMMdd}")), Venue);

    public static CandleSeries Series(MarketKey market) => new(market, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    /// <summary>Price decimals fine enough for every file, and the smallest step of a spot order.</summary>
    private static (Currency Coin, byte Spot, byte Step, byte Future) Terms(string code) => code switch
    {
        "BTC" => (Currencies.BTC, 2, 5, 1),
        "ETH" => (Currencies.ETH, 2, 4, 2),
        "BNB" => (Currencies.BNB, 4, 3, 3),
        "XRP" => (Currencies.XRP, 5, 1, 5),
        "ADA" => (Currencies.ADA, 5, 1, 5),
        "LINK" => (Currencies.LINK, 4, 2, 4),
        "BCH" => (Currency.FromCode("BCH"), 2, 3, 2),
        "DOT" => (Currencies.DOT, 4, 2, 4),
        "LTC" => (Currencies.LTC, 2, 3, 2),
        _ => throw new ArgumentException($"This tool does not know {code}.", nameof(code)),
    };

    /// <summary>Dollars of one contract, set by the exchange: 100 for bitcoin, 10 for every other coin.</summary>
    public static decimal Face(string code) => code == "BTC" ? 100m : 10m;

    public static CurrencyPair Spot(string code)
    {
        (Currency coin, byte price, byte size, _) = Terms(code);
        return new CurrencyPair(new InstrumentSpec
        {
            Id = SpotKey(code),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = coin,
            PricePrecision = price,
            SizePrecision = size,
            PriceIncrement = new Price(Step(price), price),
            SizeIncrement = new Quantity(Step(size), size),
            MinQuantity = new Quantity(Step(size), size),
            MarginInit = 1m,
            MarginMaint = 0m,
            MakerFee = 0.0010m,
            TakerFee = 0.0010m,
        });
    }

    /// <summary>A dated future, delivered at 08:00 UTC of its day, margined and settled in the coin.</summary>
    public static CryptoFuture Future(string code, DateOnly delivery) => new(
        Inverse(code, FutureKey(code, delivery), InstrumentClass.Future), Terms(code).Coin, new UnixNanos(DeliveryTime(delivery) - (200L * Day)), new UnixNanos(DeliveryTime(delivery)));

    public static CryptoPerpetual Perp(string code) => new(Inverse(code, PerpKey(code), InstrumentClass.Swap));

    private static InstrumentSpec Inverse(string code, MarketKey id, InstrumentClass kind)
    {
        (Currency coin, _, _, byte price) = Terms(code);
        return new InstrumentSpec
        {
            Id = id,
            AssetClass = AssetClass.Crypto,
            InstrumentClass = kind,
            QuoteCurrency = Currencies.USD,
            BaseCurrency = coin,
            SettlementCurrency = coin,
            IsInverse = true,
            Multiplier = new Quantity(Face(code), 0),
            PricePrecision = price,
            SizePrecision = 0,
            PriceIncrement = new Price(Step(price), price),
            SizeIncrement = new Quantity(1m, 0),
            MinQuantity = new Quantity(1m, 0),
            MarginInit = 0.05m,
            MarginMaint = 0.025m,
            MakerFee = 0.0005m,
            TakerFee = 0.0005m,
        };
    }

    public static long DeliveryTime(DateOnly day) => At(day) + (8L * Hour);

    public static long At(DateOnly day) => UnixNanos.FromDateTimeOffset(new DateTimeOffset(day, TimeOnly.MinValue, TimeSpan.Zero)).Value;

    /// <summary>Quarterly futures are delivered on the last Friday of March, June, September and December.</summary>
    public static IEnumerable<DateOnly> Deliveries(DateOnly from, DateOnly to)
    {
        for (DateOnly month = new(from.Year, 1, 1); month <= to; month = month.AddMonths(3))
        {
            DateOnly day = month.AddMonths(3).AddDays(-1);
            while (day.DayOfWeek != DayOfWeek.Friday)
            {
                day = day.AddDays(-1);
            }

            if (day >= from && day <= to)
            {
                yield return day;
            }
        }
    }

    /// <summary>A catalog to write to. One that is already there is refused, because the same candles would be in it twice.</summary>
    public static MarketArchive NewCatalog(string path) => Directory.Exists(path)
        ? throw new InvalidOperationException($"{path} is already there. Delete it or name another folder. Downloaded files are kept apart from it and are not fetched again.")
        : new MarketArchive(path);

    /// <summary>All of a stream, read to its end.</summary>
    public static List<T> Read<T>(IAsyncEnumerable<T> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        List<T> all = [];
        IAsyncEnumerator<T> stream = source.GetAsyncEnumerator();
        try
        {
            while (stream.MoveNextAsync().AsTask().GetAwaiter().GetResult())
            {
                all.Add(stream.Current);
            }
        }
        finally
        {
            stream.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        return all;
    }

    public static Dictionary<long, Bar> Candles(MarketArchive catalog, MarketKey market)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return Read(catalog.StreamBarsAsync(Series(market))).ToDictionary(b => b.EventTime.Value);
    }

    public static string Stamp(long at, string format = "yyyy-MM-dd HH:mm") => new UnixNanos(at).ToDateTimeOffset().UtcDateTime.ToString(format, CultureInfo.InvariantCulture);

    private static decimal Step(byte decimals)
    {
        decimal step = 1m;
        for (int i = 0; i < decimals; i++)
        {
            step /= 10m;
        }

        return step;
    }
}
