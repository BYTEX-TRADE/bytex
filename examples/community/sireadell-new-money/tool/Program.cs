using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

// Writes the tables made by prepare.py into the Engine's catalog. The command line can import candles but not funding.
// Arguments: the folder with the tables, the catalog folder, then the coins.
if (args.Length < 3)
{
    Console.Error.WriteLine("Usage: <tables> <catalog> <coin>...");
    return 2;
}

const long Millisecond = 1_000_000L;
Dictionary<string, byte> sizes = new(StringComparer.Ordinal)
{
    // Decimals of the smallest order Binance takes today for each perpetual.
    ["BTC"] = 3, ["ETH"] = 3, ["SAND"] = 0, ["1000SHIB"] = 0, ["MANA"] = 0, ["GALA"] = 0, ["SOL"] = 2, ["BNB"] = 2, ["XRP"] = 1, ["AVAX"] = 0, ["LTC"] = 3, ["DOT"] = 1,
};
MarketArchive catalog = new(args[1]);
foreach (string code in args[2..])
{
    string[][] perp = Read($"perp-{code}.csv");
    string[][] funding = Read($"funding-{code}.csv");
    CryptoPerpetual future = new(Spec(new MarketKey(new Symbol(code + "USDT-PERP"), new Venue("BINANCE")), InstrumentClass.Swap, code, Currencies.USDT, Places(perp), sizes[code]));
    // The count of open contracts, in coins, travels as the close of a daily candle on a venue of its own, where nothing trades.
    string[][] open = [.. Read($"open-{code}.csv").Select(r => new[] { r[0], r[1], r[1], r[1], r[1], "1" })];
    CurrencyPair count = new(Spec(new MarketKey(new Symbol(code + "-OPEN"), new Venue("CONTRACTS")), InstrumentClass.Spot, code, Currencies.USDT, Places(open), 0));
    await catalog.WriteInstrumentsAsync([future, count]);
    await catalog.WriteBarsAsync(Bars(perp, future, new SamplingRule(8, SamplingMethod.Hour, PriceType.Last)));
    await catalog.WriteBarsAsync(Bars(open, count, new SamplingRule(1, SamplingMethod.Day, PriceType.Last)));
    await catalog.WriteFundingRatesAsync([.. funding.Select(f => new FundingRateUpdate(future.Id, Number(f[1]), null, At(f[0]), At(f[0])))]);
    Console.WriteLine($"{code}: {perp.Length} candles and {funding.Length} funding payments from Binance, {open.Length} Sundays of open contracts");
}

return 0;

string[][] Read(string name) => [.. File.ReadLines(Path.Combine(args[0], name)).Skip(1).Select(line => line.Split(','))];

static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

static UnixNanos At(string milliseconds) => new(long.Parse(milliseconds, CultureInfo.InvariantCulture) * Millisecond);

static byte Places(string[][] rows) => (byte)rows.Max(r => r[1..5].Max(p => p.Contains('.', StringComparison.Ordinal) ? p.TrimEnd('0').Length - p.IndexOf('.', StringComparison.Ordinal) - 1 : 0));

static decimal Step(byte places) => new(1, 0, 0, false, places);

static InstrumentSpec Spec(MarketKey id, InstrumentClass kind, string code, Currency quote, byte price, byte size) => new()
{
    Id = id,
    RawSymbol = id.Symbol,
    AssetClass = AssetClass.Crypto,
    InstrumentClass = kind,
    BaseCurrency = Currency.FromCode(code),
    QuoteCurrency = quote,
    SettlementCurrency = quote,
    PricePrecision = price,
    SizePrecision = size,
    PriceIncrement = new Price(Step(price), price),
    SizeIncrement = new Quantity(Step(size), size),
    MarginInit = kind == InstrumentClass.Swap ? 0.05m : 1m,
    MarginMaint = kind == InstrumentClass.Swap ? 0.025m : 0m,
};

static Bar[] Bars(string[][] rows, Instrument instrument, SamplingRule rule)
{
    CandleSeries series = new(instrument.Id, rule);
    return [.. rows.Select(r => new Bar(series, Exact(r[1]), Exact(r[2]), Exact(r[3]), Exact(r[4]), instrument.MakeQuantity(Number(r[5])), At(r[0]), At(r[0])))];

    Price Exact(string text)
    {
        Price price = instrument.MakePrice(Number(text));
        return price.Value == Number(text) ? price : throw new InvalidOperationException($"{instrument.Id}: {text} has too many decimals.");
    }
}
