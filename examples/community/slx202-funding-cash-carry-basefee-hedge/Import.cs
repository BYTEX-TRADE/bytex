using System.Globalization;
using System.Security.Cryptography;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Slx202.FundingCarry;

/// <summary>Offline entry point only. CLI plugin discovery never runs this method.</summary>
internal static class Import
{
    internal static readonly MarketKey Spot = MarketKey.Parse("bx-market:v2/BINANCE/ETHUSDT");
    internal static readonly MarketKey Swap = MarketKey.Parse("bx-market:v2/BINANCEUSDM/ETHUSDT-PERP");

    internal static CandleSeries Hourly(MarketKey key) =>
        new(key, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    private static async Task Main(string[] args)
    {
        if (args.Length != 2 || Directory.Exists(args[1]))
        {
            throw new ArgumentException("Supply an input directory and a new catalog path.");
        }

        string Input(string name, string digest)
        {
            string path = Path.Combine(args[0], name);
            using FileStream stream = File.OpenRead(path);
            if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(digest, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Unexpected input revision for {name}.");
            }
            return path;
        }

        InstrumentSpec spec = new()
        {
            Id = Spot, AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
            BaseCurrency = Currencies.ETH, QuoteCurrency = Currencies.USDT,
            PriceIncrement = new Price(0.01m, 2), PricePrecision = 2,
            SizeIncrement = new Quantity(0.0001m, 4), SizePrecision = 4,
            MinNotional = new Money(5m, Currencies.USDT), MakerFee = 0.0008m, TakerFee = 0.001m,
        };
        CurrencyPair cash = new(spec);
        CryptoPerpetual perp = new(spec with
        {
            Id = Swap, InstrumentClass = InstrumentClass.Swap, MarginInit = 0.1m, MarginMaint = 0.05m,
            SizeIncrement = new Quantity(0.001m, 3), SizePrecision = 3, MakerFee = 0.0002m, TakerFee = 0.0005m,
            MinNotional = new Money(25m, Currencies.USDT),
        });

        CsvColumns columns = new() { TimestampFormat = "unix_ms" };
        var spotBars = CsvLoader.LoadBars(Input("binance-spot-ETHUSDT-1h-2025.csv",
            "7876d719adbfc409768bb855c985be4d5e07fff2774ea90ef50de2ab1c89862d"), cash, Hourly(Spot), columns);
        var swapBars = CsvLoader.LoadBars(Input("binance-usdm-ETHUSDT-1h-2025.csv",
            "c0085235ef12d28d8e4b93618c0666ea4e0b93f9e8ed320465a4e02dc467a782"), perp, Hourly(Swap), columns);
        string funding = Input("binance-usdm-ETHUSDT-funding-2025.csv",
            "52af7af2b4ef0d7cbadbbc237517a8f735c340a86d97b8adb1d52ff235aec514");
        var rates = File.ReadLines(funding).Skip(1).Select(line =>
        {
            string[] row = line.Split(',');
            UnixNanos ts = UnixNanos.FromMilliseconds(long.Parse(row[0], CultureInfo.InvariantCulture));
            return new FundingRateUpdate(Swap, decimal.Parse(row[1], CultureInfo.InvariantCulture), null, ts, ts);
        }).ToArray();

        MarketArchive catalog = new(args[1]);
        await catalog.WriteInstrumentsAsync([cash, perp]);
        await catalog.WriteBarsAsync(spotBars);
        await catalog.WriteBarsAsync(swapBars);
        await catalog.WriteFundingRatesAsync(rates);
        Console.WriteLine($"Catalog contains {spotBars.Count} spot bars, {swapBars.Count} swaps and {rates.Length} funding events.");
    }
}
