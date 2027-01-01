#:project ../../../src/Bytex.Adapters.Bybit/Bytex.Adapters.Bybit.csproj
#:project ../../../src/Bytex.Data/Bytex.Data.csproj
#:property PublishAot=false

using System.Globalization;
using Bytex.Adapters.Bybit;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

if (args.Length != 2 || !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int year)
    || year is < 2021 or > 2026 || string.IsNullOrWhiteSpace(args[0]))
{
    throw new ArgumentException("Usage: Fetch.cs <new-catalog-directory> <year from 2021 through 2026>");
}

string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[0]));
if (Path.Exists(destination))
{
    throw new IOException($"Refusing to append to {destination}.");
}

var start = new DateTimeOffset(year, year == 2021 ? 4 : 1, 1, 0, 0, 0, TimeSpan.Zero);
var end = year == 2026 ? start.AddMonths(11) : new DateTimeOffset(year + 1, 1, 1, 0, 0, 0, TimeSpan.Zero);
string staging = destination + "." + Guid.NewGuid().ToString("N");
using var http = new BybitHttp(new BybitDataClientConfig { ProductType = BybitProductType.Linear });
try
{
    MarketArchive archive = new(staging);
    CryptoPerpetual btc = Contract(Currencies.BTC, new Price(0.10m, 2), new Quantity(0.001m, 3), 150m);
    CryptoPerpetual eth = Contract(Currencies.ETH, new Price(0.01m, 2), new Quantity(0.01m, 2), 2000m);
    await archive.WriteInstrumentsAsync([btc, eth]);
    foreach (var instrument in new[] { btc, eth })
    {
        CandleSeries series = new(instrument.Id, new SamplingRule(4, SamplingMethod.Hour, PriceType.Last));
        var bars = await BybitHistory.FetchBarsAsync(http, instrument, series, start.AddHours(4), end.AddHours(-4));
        CheckGrid(bars, 4);
        await archive.WriteBarsAsync(bars);
    }
    var rates = await BybitHistory.FetchFundingRatesAsync(http, btc.Id, start.AddHours(8), end);
    CheckGrid(rates, 8);
    await archive.WriteFundingRatesAsync(rates);
    Directory.Move(staging, destination);
}
finally
{
    if (Directory.Exists(staging))
    {
        Directory.Delete(staging, recursive: true);
    }
}

void CheckGrid<T>(IReadOnlyList<T> rows, int hours) where T : IData
{
    var due = start;
    foreach (var item in rows)
    {
        due = due.AddHours(hours);
        var expected = UnixNanos.FromDateTimeOffset(due);
        if (item.EventTime != expected || item.CreatedTime != expected)
        {
            throw new InvalidDataException($"Expected {expected}, got {item.EventTime} / {item.CreatedTime}.");
        }
    }
    if (due != end)
    {
        throw new InvalidDataException("Incomplete Bybit history.");
    }
}

static CryptoPerpetual Contract(Currency asset, Price tick, Quantity step, decimal maxMarketSize)
{
    string symbol = asset.Code + "USDT";
    return new CryptoPerpetual(new InstrumentSpec
    {
        Id = BybitVenue.ToMarketKey(symbol, BybitProductType.Linear),
        RawSymbol = new Symbol(symbol),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = asset,
        QuoteCurrency = Currencies.USDT,
        PricePrecision = tick.Precision,
        PriceIncrement = tick,
        SizePrecision = step.Precision,
        SizeIncrement = step,
        MinQuantity = step,
        MaxQuantity = new Quantity(maxMarketSize, step.Precision),
        MinNotional = new Money(5m, Currencies.USDT),
        MarginInit = 0.0066m,
        MarginMaint = 0.0033m,
        MarginSource = MarginSource.VenuePerContract,
        MaxLeverage = 150m,
        MakerFee = 0.0002m,
        TakerFee = 0.00055m,
    });
}
