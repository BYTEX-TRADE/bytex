using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Sireadell.ClosedOnSunday.Tool;

/// <summary>The markets, and the time arithmetic of candles of one hour. An hour is a count of full hours since 1970, UTC.</summary>
public static class Markets
{
    public const long Hour = 3_600_000_000_000L;

    public static readonly Venue Venue = new("BINANCE");

    /// <summary>The four markets of the pass marks: the ones of the development set that still trade.</summary>
    public static readonly string[] Main = ["EURUSDT", "PAXGUSDT", "USDTTRY", "USDTBRL"];

    /// <summary>The second test: weaker home markets or limits on moving money. Reported in the same table, without a mark.</summary>
    public static readonly string[] Second = ["USDTZAR", "USDTMXN", "USDTCOP", "USDTPLN", "USDTARS", "USDTUAH"];

    public static readonly string[] Development = ["EURUSDT", "GBPUSDT", "AUDUSDT", "PAXGUSDT", "USDTTRY", "USDTBRL"];

    /// <summary>A control: large coins, whose market never shuts.</summary>
    public static readonly string[] Coins = ["BTCUSDT", "ETHUSDT", "BNBUSDT", "XRPUSDT", "ADAUSDT", "LTCUSDT", "LINKUSDT", "SOLUSDT", "DOGEUSDT", "DOTUSDT", "AVAXUSDT", "MATICUSDT"];

    public static string[] Set(string name) => name switch
    {
        "all" => [.. Main, .. Second],
        "main" => Main,
        "second" => Second,
        "development" => Development,
        "coins" => Coins,
        _ => throw new ArgumentException($"--set is all, main, second, development or coins, not {name}."),
    };

    public static MarketKey Key(string symbol) => new(new Symbol(symbol), Venue);

    public static CandleSeries Series(string symbol) => new(Key(symbol), new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    /// <summary>What is bought and what is paid. In every pair here one of the two is USDT.</summary>
    public static (string Bought, string Paid) Split(string symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        return symbol.StartsWith("USDT", StringComparison.Ordinal) ? ("USDT", symbol[4..]) : (symbol[..^4], "USDT");
    }

    /// <summary>
    /// A spot market. Price and lot steps are the finest that its own candles show, since the archive has no list of past
    /// ones. The fee is set in the run file.
    /// </summary>
    public static CurrencyPair Pair(string symbol, int priceDecimals, int sizeDecimals)
    {
        (string bought, string paid) = Split(symbol);
        return new CurrencyPair(new InstrumentSpec
        {
            Id = Key(symbol),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currency.FromCode(paid),
            BaseCurrency = Currency.FromCode(bought),
            PricePrecision = (byte)priceDecimals,
            SizePrecision = (byte)sizeDecimals,
            PriceIncrement = new Price(Step(priceDecimals), (byte)priceDecimals),
            SizeIncrement = new Quantity(Step(sizeDecimals), (byte)sizeDecimals),
            MinQuantity = new Quantity(Step(sizeDecimals), (byte)sizeDecimals),
            MakerFee = 0.001m,
            TakerFee = 0.001m,
        });
    }

    /// <summary>A candle is stamped at the end of its hour, which is how the Engine reads a time bar.</summary>
    public static Bar ToBar(Instrument pair, HourCandle c)
    {
        ArgumentNullException.ThrowIfNull(pair);
        UnixNanos end = new((c.Start + 1L) * Hour);
        Price Exact(decimal value) => pair.MakePrice(value) is var price && price.Value == value
            ? price
            : throw new InvalidOperationException($"{pair.Id}: price {value} has more decimals than its market.");
        return new Bar(new CandleSeries(pair.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last)), Exact(c.Open), Exact(c.High), Exact(c.Low), Exact(c.Close), pair.MakeQuantity(c.Volume), end, end);
    }

    /// <summary>A catalog that is not there yet. Writing into an old one would add every candle a second time.</summary>
    public static MarketArchive NewCatalog(string path) => Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any()
        ? throw new InvalidOperationException($"{path} already holds a catalog. Delete it first, or name another folder.")
        : new MarketArchive(path);

    public static DateTime Time(long hour) => DateTime.UnixEpoch.AddHours(hour);

    public static long Of(DateTime time) => (long)(time - DateTime.UnixEpoch).TotalHours;

    public static string Stamp(long hour) => Time(hour).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static decimal Step(int decimals) => new(1, 0, 0, false, (byte)decimals);
}
