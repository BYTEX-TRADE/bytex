using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace VpinKellyGuard.Tests;

internal static class TestInstruments
{
    public static readonly Venue Sim = new("SIM");

    public static CurrencyPair BtcUsdt(Venue? venue = null) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("BTCUSDT"), venue ?? Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        PricePrecision = 2,
        SizePrecision = 6,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.000001m, 6),
        MinQuantity = new Quantity(0.00001m, 6),
        MinNotional = new Money(10m, Currencies.USDT),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });
}
