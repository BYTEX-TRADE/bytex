#:project ../../../src/Bytex.Adapters.Binance/Bytex.Adapters.Binance.csproj
#:project ../../../src/Bytex.Data/Bytex.Data.csproj
#:property PublishAot=false

// Builds the catalog the backtest reads, from Binance's public spot and USD-M endpoints. No key is needed.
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

// The 30 most traded USDT perpetuals of the six months before each period, with the decimals the prices and volumes of
// the spot pair and of the contract are published in. Frozen here because the venue no longer describes delisted ones.
(string Base, byte SpotPrice, byte SpotSize, byte PerpPrice, byte PerpSize)[] universe = early ?
[
    ("BTC", 2, 6, 2, 3), ("ETH", 2, 5, 2, 3), ("XRP", 5, 2, 4, 1), ("LINK", 4, 3, 3, 2), ("LTC", 2, 5, 2, 3),
    ("BCH", 2, 5, 2, 3), ("ADA", 5, 2, 5, 0), ("BNB", 4, 4, 3, 2), ("EOS", 4, 2, 3, 1), ("XLM", 5, 2, 5, 0),
    ("TRX", 5, 1, 5, 0), ("XTZ", 4, 2, 3, 1), ("VET", 6, 1, 6, 0), ("ETC", 4, 3, 3, 2), ("COMP", 2, 5, 2, 3),
    ("ATOM", 3, 3, 3, 2), ("ZEC", 2, 5, 2, 3), ("THETA", 5, 3, 4, 1), ("ALGO", 4, 3, 4, 1), ("NEO", 3, 3, 3, 2),
    ("XMR", 2, 5, 2, 3), ("ZIL", 5, 1, 5, 0), ("ONT", 4, 3, 4, 1), ("DASH", 2, 5, 2, 3), ("IOST", 6, 0, 6, 0),
    ("KNC", 3, 3, 5, 0), ("ZRX", 4, 2, 4, 1), ("QTUM", 3, 3, 3, 1), ("BAT", 4, 2, 4, 1), ("IOTA", 4, 2, 4, 1),
] :
[
    ("BTC", 2, 6, 1, 3), ("ETH", 2, 5, 2, 3), ("DOGE", 5, 1, 5, 0), ("SOL", 2, 3, 3, 2), ("ETC", 2, 2, 3, 2),
    ("XRP", 4, 2, 4, 1), ("MATIC", 4, 1, 4, 0), ("BNB", 2, 4, 2, 2), ("CHZ", 5, 1, 5, 0), ("ADA", 4, 1, 4, 0),
    ("GMT", 5, 1, 6, 0), ("APE", 4, 2, 4, 0), ("AVAX", 3, 3, 3, 0), ("1000SHIB", 8, 0, 6, 0), ("LTC", 2, 3, 2, 3),
    ("LINK", 3, 2, 3, 2), ("OP", 4, 2, 5, 1), ("EOS", 4, 1, 3, 1), ("NEAR", 3, 2, 3, 0), ("ATOM", 3, 3, 3, 2),
    ("FIL", 4, 2, 4, 1), ("DOT", 3, 3, 4, 1), ("MASK", 3, 1, 4, 0), ("AXS", 3, 2, 4, 0), ("DYDX", 5, 2, 5, 1),
    ("SAND", 5, 1, 5, 0), ("CRV", 4, 1, 4, 1), ("FTM", 4, 0, 4, 0), ("UNFI", 3, 1, 3, 1), ("WAVES", 3, 2, 4, 1),
];

string staging = args[1] + ".partial";
if (Directory.Exists(staging))
{
    Directory.Delete(staging, recursive: true); // left by a fetch that was cut off
}

MarketArchive archive = new(staging);
using BinanceHttp spotHttp = new(new BinanceDataClientConfig { AccountType = BinanceAccountType.Spot, BaseUrlHttp = "https://data-api.binance.vision" });
using BinanceHttp perpHttp = new(new BinanceDataClientConfig { AccountType = BinanceAccountType.UsdMFutures });
int bars = 0, rates = 0;
foreach ((string code, byte spotPrice, byte spotSize, byte perpPrice, byte perpSize) in universe)
{
    string coin = code.StartsWith("1000", StringComparison.Ordinal) ? code[4..] : code;
    CurrencyPair spot = new(Describe($"{coin}USDT", coin, spotPrice, spotSize, takerFee: 0.001m));
    CryptoPerpetual perpetual = new(Describe($"{code}USDT-PERP", code, perpPrice, perpSize, takerFee: 0.0005m));
    IReadOnlyList<Bar> spotBars = await BarsAsync(spotHttp, spot);
    IReadOnlyList<Bar> perpBars = await BarsAsync(perpHttp, perpetual);
    IReadOnlyList<FundingRateUpdate> funding = await BinanceHistory.FetchFundingRatesAsync(perpHttp, perpetual.Id, start, end);
    await archive.WriteInstrumentsAsync([spot, perpetual]);
    await archive.WriteBarsAsync(spotBars);
    await archive.WriteBarsAsync(perpBars);
    await archive.WriteFundingRatesAsync(funding);
    bars += spotBars.Count + perpBars.Count;
    rates += funding.Count;
    Console.WriteLine($"{code}: {spotBars.Count} spot bars, {perpBars.Count} perpetual bars, {funding.Count} funding rates");
    await Task.Delay(3000); // the funding endpoint allows 500 requests in five minutes
}

Directory.Move(staging, args[1]);
Console.WriteLine($"Total: {bars} bars, {rates} funding rates");
return 0;

// After a delisting the venue goes on publishing flat bars with no volume; those are not prices.
async Task<IReadOnlyList<Bar>> BarsAsync(BinanceHttp http, Instrument instrument)
{
    CandleSeries series = CandleSeries.Parse($"bx-candle:v2/BINANCE/{instrument.Id.Value.Split('/')[^1]}/day/1/last/provider");
    return [.. (await BinanceHistory.FetchBarsAsync(http, instrument, series, start, end)).Where(b => b.Volume.Value > 0m)];
}

InstrumentSpec Describe(string symbol, string code, byte pricePrecision, byte sizePrecision, decimal takerFee)
{
    Quantity lot = new(PowerOfTen(sizePrecision), sizePrecision);
    return new InstrumentSpec
    {
        Id = CandleSeries.Parse($"bx-candle:v2/BINANCE/{symbol}/day/1/last/provider").MarketKey,
        RawSymbol = new Symbol(symbol.Replace("-PERP", "", StringComparison.Ordinal)),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = symbol.EndsWith("-PERP", StringComparison.Ordinal) ? InstrumentClass.Swap : InstrumentClass.Spot,
        BaseCurrency = Currency.FromCode(code),
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = pricePrecision,
        PriceIncrement = new Price(PowerOfTen(pricePrecision), pricePrecision),
        SizePrecision = sizePrecision,
        SizeIncrement = lot,
        MinQuantity = lot,
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
        MakerFee = takerFee,
        TakerFee = takerFee,
        EventTime = UnixNanos.FromDateTimeOffset(start),
        CreatedTime = UnixNanos.FromDateTimeOffset(start),
    };
}

static decimal PowerOfTen(byte decimals) => new(1, 0, 0, false, decimals);
