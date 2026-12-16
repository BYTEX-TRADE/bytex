#:project ../../../src/Bytex.Adapters.Binance/Bytex.Adapters.Binance.csproj
#:project ../../../src/Bytex.Data/Bytex.Data.csproj
#:property PublishAot=false

// Builds the catalog the backtest reads, from Binance's public USD-M endpoints. No key is needed.
// Usage: dotnet run --file Fetch.cs -- <2021|2023> <new-catalog-directory>
using Bytex.Adapters.Binance;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

if (args.Length != 2 || args[0] is not ("2021" or "2023") || Path.Exists(args[1]))
{
    Console.Error.WriteLine("Give the first year, 2021 or 2023, and a directory that does not exist yet.");
    return 1;
}

bool early = args[0] == "2021";
DateTimeOffset start = early ? new(2020, 12, 25, 0, 0, 0, TimeSpan.Zero) : new(2022, 12, 25, 0, 0, 0, TimeSpan.Zero);
DateTimeOffset end = early ? new(2022, 12, 26, 0, 0, 0, TimeSpan.Zero) : new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);

// The 30 most traded USDT perpetuals of the six months before each period, with the decimals their prices and volumes
// are published in. Frozen here because the venue no longer describes the ones it has delisted.
(string Base, byte Price, byte Size)[] universe = early ?
[
    ("BTC", 2, 3), ("ETH", 2, 3), ("XRP", 4, 1), ("LINK", 3, 2), ("LTC", 2, 3), ("BCH", 2, 3), ("ADA", 5, 0), ("BNB", 3, 2),
    ("EOS", 3, 1), ("XLM", 5, 0), ("TRX", 5, 0), ("XTZ", 3, 1), ("VET", 6, 0), ("ETC", 3, 2), ("COMP", 2, 3), ("ATOM", 3, 2),
    ("ZEC", 2, 3), ("THETA", 4, 1), ("ALGO", 4, 1), ("NEO", 3, 2), ("XMR", 2, 3), ("ZIL", 5, 0), ("ONT", 4, 1), ("DASH", 2, 3),
    ("IOST", 6, 0), ("KNC", 5, 0), ("ZRX", 4, 1), ("QTUM", 3, 1), ("BAT", 4, 1), ("IOTA", 4, 1),
] :
[
    ("BTC", 1, 3), ("ETH", 2, 3), ("DOGE", 5, 0), ("SOL", 3, 2), ("ETC", 3, 2), ("XRP", 4, 1), ("MATIC", 4, 0), ("BNB", 2, 2),
    ("CHZ", 5, 0), ("ADA", 4, 0), ("GMT", 6, 0), ("APE", 4, 0), ("AVAX", 3, 0), ("1000SHIB", 6, 0), ("LTC", 2, 3), ("LINK", 3, 2),
    ("OP", 5, 1), ("EOS", 3, 1), ("NEAR", 3, 0), ("ATOM", 3, 2), ("FIL", 6, 1), ("DOT", 4, 1), ("MASK", 4, 0), ("AXS", 4, 0),
    ("DYDX", 5, 1), ("SAND", 5, 0), ("CRV", 4, 1), ("FTM", 4, 0), ("UNFI", 3, 1), ("WAVES", 4, 1),
];

string staging = args[1] + ".partial";
if (Directory.Exists(staging))
{
    Directory.Delete(staging, recursive: true); // left by a fetch that was cut off
}

MarketArchive archive = new(staging);
using BinanceHttp http = new(new BinanceDataClientConfig { AccountType = BinanceAccountType.UsdMFutures });
int bars = 0, rates = 0;
foreach ((string code, byte pricePrecision, byte sizePrecision) in universe)
{
    CandleSeries series = CandleSeries.Parse($"bx-candle:v2/BINANCE/{code}USDT-PERP/day/1/last/provider");
    Price tick = new(PowerOfTen(pricePrecision), pricePrecision);
    Quantity lot = new(PowerOfTen(sizePrecision), sizePrecision);
    CryptoPerpetual contract = new(new InstrumentSpec
    {
        Id = series.MarketKey,
        RawSymbol = new Symbol(code + "USDT"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currency.FromCode(code),
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = pricePrecision,
        PriceIncrement = tick,
        SizePrecision = sizePrecision,
        SizeIncrement = lot,
        MinQuantity = lot,
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
        EventTime = UnixNanos.FromDateTimeOffset(start),
        CreatedTime = UnixNanos.FromDateTimeOffset(start),
    });

    // After a delisting the venue goes on publishing flat bars with no volume; those are not prices.
    List<Bar> traded = [.. (await BinanceHistory.FetchBarsAsync(http, contract, series, start, end)).Where(b => b.Volume.Value > 0m)];
    IReadOnlyList<FundingRateUpdate> funding = await BinanceHistory.FetchFundingRatesAsync(http, contract.Id, start, end);
    await archive.WriteInstrumentsAsync([contract]);
    await archive.WriteBarsAsync(traded);
    await archive.WriteFundingRatesAsync(funding);
    bars += traded.Count;
    rates += funding.Count;
    Console.WriteLine($"{code}: {traded.Count} bars, {funding.Count} funding rates, last bar {traded[^1].EventTime}");
    await Task.Delay(3000); // the funding endpoint allows 500 requests in five minutes
}

Directory.Move(staging, args[1]);
Console.WriteLine($"Total: {bars} bars, {rates} funding rates");
return 0;

static decimal PowerOfTen(byte decimals) => new(1, 0, 0, false, decimals);
