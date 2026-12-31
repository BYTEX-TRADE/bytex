using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace ExitPilot;

/// <summary>The accounts of the simulation and the two markets that are traded: ETH in the wallet and the ETH perpetual on each exchange.</summary>
public static class Markets
{
    /// <summary>The owner's own wallet. ETH is sold here after the payout.</summary>
    public const string Wallet = "WALLET";

    /// <summary>Money that has left one account and hasn't reached the next one yet.</summary>
    public const string OnTheWay = "ONTHEWAY";

    /// <summary>The three exchanges that carry the short. All three use the same prices and funding rates.</summary>
    public static readonly IReadOnlyList<string> Exchanges = ["EXCHANGE1", "EXCHANGE2", "EXCHANGE3"];

    /// <summary>0.1% on each sale of ETH.</summary>
    public const decimal SpotFee = 0.001m;

    /// <summary>0.05% each time a short opens or closes.</summary>
    public const decimal PerpetualFee = 0.0005m;

    public static CurrencyPair Spot() => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("ETHUSDT"), new Venue(Wallet)),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.ETH,
        PricePrecision = 2,
        SizePrecision = 4,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.0001m, 4),
        MakerFee = SpotFee,
        TakerFee = SpotFee,
    });

    public static CryptoPerpetual Perpetual(string exchange) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("ETHUSDT"), new Venue(exchange)),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.ETH,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MarginInit = 0.05m,
        MarginMaint = 0.01m,
        MakerFee = PerpetualFee,
        TakerFee = PerpetualFee,
    });

    public static CandleSeries Minutes(MarketKey market) => new(market, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
}
