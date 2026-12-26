using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Sireadell.ThreeTimesHindsight.Tool;

/// <summary>The ten coins, their two markets each, and the two groups they run in.</summary>
public static class Coins
{
    public static readonly string[] SetA = ["BTC", "ETH", "BNB", "XRP", "ADA"];
    public static readonly string[] SetB = ["SOL", "LTC", "DOGE", "LINK", "DOT"];

    /// <summary>Fee of one switch as a share of the position: 0.10 % on spot and 0.05 % on the perpetual.</summary>
    public const decimal SwitchFee = 0.0015m;

    public static readonly Venue Venue = new("BINANCE");

    public static MarketKey SpotKey(string code) => new(new Symbol(code + "USDT"), Venue);

    public static MarketKey PerpKey(string code) => new(new Symbol(code + "USDT-PERP"), Venue);

    public static CandleSeries Series(MarketKey market) => new(market, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    /// <summary>Price decimals fine enough for every file since 2020, and today's smallest sizes on spot and perpetual.</summary>
    private static (Currency Coin, byte Price, byte SpotSize, byte PerpSize) Terms(string code) => code switch
    {
        "BTC" => (Currencies.BTC, 2, 5, 3),
        "ETH" => (Currencies.ETH, 2, 4, 3),
        "BNB" => (Currencies.BNB, 4, 3, 2),
        "XRP" => (Currencies.XRP, 5, 1, 1),
        "ADA" => (Currencies.ADA, 5, 1, 0),
        "SOL" => (Currencies.SOL, 4, 3, 0),
        "LTC" => (Currencies.LTC, 2, 3, 3),
        "DOGE" => (Currencies.DOGE, 7, 0, 0),
        "LINK" => (Currencies.LINK, 4, 2, 2),
        "DOT" => (Currencies.DOT, 4, 2, 1),
        _ => throw new ArgumentException($"This importer does not know {code}.", nameof(code)),
    };

    /// <param name="code">The coin.</param>
    /// <param name="extraFee">Added to the fee of every fill, to stand in for slippage.</param>
    public static CurrencyPair Spot(string code, decimal extraFee = 0m)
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
            MarginInit = 1m, // Spot is bought with cash, never with a loan.
            MarginMaint = 0m,
            MakerFee = 0.0010m + extraFee,
            TakerFee = 0.0010m + extraFee,
        });
    }

    /// <inheritdoc cref="Spot"/>
    public static CryptoPerpetual Perp(string code, decimal extraFee = 0m)
    {
        (Currency coin, byte price, _, byte size) = Terms(code);
        return new CryptoPerpetual(new InstrumentSpec
        {
            Id = PerpKey(code),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = coin,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = price,
            SizePrecision = size,
            PriceIncrement = new Price(Step(price), price),
            SizeIncrement = new Quantity(Step(size), size),
            MinQuantity = new Quantity(Step(size), size),
            MarginInit = 0.05m,
            MarginMaint = 0.025m,
            MakerFee = 0.0005m + extraFee,
            TakerFee = 0.0005m + extraFee,
        });
    }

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
