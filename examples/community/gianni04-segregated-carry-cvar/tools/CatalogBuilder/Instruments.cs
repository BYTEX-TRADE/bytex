// Instrument table of the carry study. Venue facts are TODAY's (retrieved 2026-12-30), not the 2021 values:
// exchangeInfo (lot steps, min notional), public leverage brackets (first tier), VIP0 "Regular user" fees.
//   https://fapi.binance.com/fapi/v1/exchangeInfo        https://api.binance.com/api/v3/exchangeInfo
//   https://www.binance.com/bapi/futures/v1/friendly/future/common/brackets   (POST {})
//   https://www.binance.com/en/fee/schedule              (spot 10/10 bps)
//   https://www.binance.com/en/support/faq/360033544231  (USD-M 2 maker / 5 taker bps)
// Price increment = finest number of decimals found in any archived bar. Size increment = common spot/perp lattice.
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

internal static class CarryInstruments
{
    public const string SpotVenue = "BINANCESPOT";
    public const string PerpVenue = "BINANCEPERP";
    public const string UnifiedVenue = "UNI"; // one margin venue for the unified-margin ablation

    // UNI runs with NO fees block (one venue cannot hold two custom takers), so its instruments carry fee + 2 bps
    // slippage. BINANCESPOT and BINANCEPERP instruments keep the real fees; their venues add slippage with a custom fee in JSON.
    private const decimal UnifiedSlippage = 0.0002m;

    private sealed record Coin(
        Currency Base, byte PricePrecision, byte SizePrecision, decimal PerpMinNotional, decimal Maintenance, decimal MaxLeverage);

    private static readonly Coin[] Coins =
    [
        new(Currencies.BTC, 2, 3, 50m, 0.004m, 150m),
        new(Currencies.ETH, 2, 3, 20m, 0.004m, 150m),
        // SOL perp traded in whole coins in 2021-2023 (no fractional volume in the archive), so the lattice is 1.
        new(Currencies.SOL, 4, 0, 5m, 0.005m, 100m),
    ];

    /// <summary>Spot and perp of one coin share the quantity lattice on every venue.</summary>
    public static IEnumerable<(string Coin, bool IsPerp, Instrument Instrument)> All()
    {
        foreach (Coin coin in Coins)
        {
            string symbol = coin.Base.Code + "USDT";
            yield return (coin.Base.Code, false, new CurrencyPair(Spec(coin, symbol, SpotVenue) with
            {
                MinNotional = new Money(5m, Currencies.USDT),
                MarginSource = MarginSource.NotMargined,
                MakerFee = 0.0010m,
                TakerFee = 0.0010m,
            }));
            yield return (coin.Base.Code, true, Perp(coin, symbol, PerpVenue));
            // UNI: spot is margined there, not paid. MarginInit 1 makes it fully funded; MarginMaint 0 = no haircut.
            yield return (coin.Base.Code, false, new CurrencyPair(Spec(coin, symbol, UnifiedVenue) with
            {
                MinNotional = new Money(5m, Currencies.USDT),
                MarginInit = 1m,
                MarginMaint = 0m,
                MakerFee = 0.0010m,
                TakerFee = 0.0010m + UnifiedSlippage,
            }));
            yield return (coin.Base.Code, true, Perp(coin, symbol + "-PERP", UnifiedVenue, UnifiedSlippage));
        }
    }

    private static CryptoPerpetual Perp(Coin coin, string symbol, string venue, decimal slippage = 0m) => new(Spec(coin, symbol, venue) with
    {
        InstrumentClass = InstrumentClass.Swap,
        MinNotional = new Money(coin.PerpMinNotional, Currencies.USDT),
        MarginInit = 1m / coin.MaxLeverage,
        MarginMaint = coin.Maintenance,
        MarginSource = MarginSource.VenuePerContract,
        MaxLeverage = coin.MaxLeverage,
        MakerFee = 0.0002m,
        TakerFee = 0.0005m + slippage,
    });

    private static InstrumentSpec Spec(Coin coin, string symbol, string venue)
    {
        decimal price = 1m / Pow10(coin.PricePrecision);
        decimal size = 1m / Pow10(coin.SizePrecision);
        return new InstrumentSpec
        {
            Id = new MarketKey(new Symbol(symbol), new Venue(venue)),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            BaseCurrency = coin.Base,
            QuoteCurrency = Currencies.USDT,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = coin.PricePrecision,
            SizePrecision = coin.SizePrecision,
            PriceIncrement = new Price(price, coin.PricePrecision),
            SizeIncrement = new Quantity(size, coin.SizePrecision),
            MinQuantity = new Quantity(size, coin.SizePrecision),
        };
    }

    private static decimal Pow10(int n)
    {
        decimal value = 1m;
        for (int i = 0; i < n; i++)
        {
            value *= 10m;
        }

        return value;
    }
}
