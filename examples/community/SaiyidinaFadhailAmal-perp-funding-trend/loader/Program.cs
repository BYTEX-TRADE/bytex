using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace PerpCatalogLoader;

internal static class Program
{
    private sealed record ContractSpec(
        string Symbol,
        string BaseCode,
        byte PricePrecision,
        decimal PriceTick,
        byte SizePrecision,
        decimal SizeStep,
        decimal MinQty);

    private static readonly ContractSpec[] Contracts =
    [
        new("BTCUSDT", "BTC", 2, 0.10m, 3, 0.001m, 0.001m),
        new("ETHUSDT", "ETH", 2, 0.01m, 3, 0.001m, 0.001m),
        new("SOLUSDT", "SOL", 2, 0.01m, 2, 0.01m, 0.01m),
        new("BNBUSDT", "BNB", 2, 0.01m, 2, 0.01m, 0.01m),
    ];

    // Realistic Binance USD-M Futures VIP0 fees (2 bps maker, 5 bps taker) and conservative 10% init / 5% maint margin.
    private const decimal MakerFee = 0.0002m;
    private const decimal TakerFee = 0.0005m;
    private const decimal MarginInit = 0.10m;
    private const decimal MarginMaint = 0.05m;
    private const long EightHoursNanos = 8L * 3600L * 1_000_000_000L;

    public static async Task<int> Main(string[] args)
    {
        string dataDir = args.Length > 0 ? args[0] : "./data";
        string catalogDir = args.Length > 1 ? args[1] : "./catalog";

        if (!Directory.Exists(dataDir))
        {
            Console.Error.WriteLine($"Data directory not found: {Path.GetFullPath(dataDir)}");
            return 1;
        }

        MarketArchive archive = new(catalogDir);
        List<Instrument> instruments = [];

        foreach (ContractSpec c in Contracts)
        {
            MarketKey key = MarketKey.Parse($"bx-market:v2/BINANCE/{c.Symbol}-PERP");
            CryptoPerpetual perp = new(new InstrumentSpec
            {
                Id = key,
                RawSymbol = new Symbol(c.Symbol),
                AssetClass = AssetClass.Crypto,
                InstrumentClass = InstrumentClass.Swap,
                BaseCurrency = Currency.FromCode(c.BaseCode, 8),
                QuoteCurrency = Currencies.USDT,
                SettlementCurrency = Currencies.USDT,
                PricePrecision = c.PricePrecision,
                SizePrecision = c.SizePrecision,
                PriceIncrement = new Price(c.PriceTick, c.PricePrecision),
                SizeIncrement = new Quantity(c.SizeStep, c.SizePrecision),
                MinQuantity = new Quantity(c.MinQty, c.SizePrecision),
                MakerFee = MakerFee,
                TakerFee = TakerFee,
                MarginInit = MarginInit,
                MarginMaint = MarginMaint,
            });
            instruments.Add(perp);
        }

        await archive.WriteInstrumentsAsync(instruments).ConfigureAwait(false);

        for (int i = 0; i < Contracts.Length; i++)
        {
            ContractSpec c = Contracts[i];
            Instrument inst = instruments[i];
            string lower = c.Symbol.ToLowerInvariant();

            string barPath = Path.Combine(dataDir, $"{lower}_perp_4h.csv");
            string fundPath = Path.Combine(dataDir, $"{lower}_perp_funding.csv");

            CandleSeries series = CandleSeries.Parse($"bx-candle:v2/BINANCE/{c.Symbol}-PERP/hour/4/last/provider");
            List<Bar> bars = LoadBars(barPath, inst, series);
            await archive.WriteBarsAsync(bars).ConfigureAwait(false);

            List<FundingRateUpdate> funding = LoadFunding(fundPath, inst.Id);
            await archive.WriteFundingRatesAsync(funding).ConfigureAwait(false);

            Console.WriteLine($"Loaded {inst.Id}: {bars.Count} 4h bars, {funding.Count} 8h funding settlements");
        }

        Console.WriteLine($"Catalog ready at {Path.GetFullPath(catalogDir)}");
        return 0;
    }

    private static List<Bar> LoadBars(string path, Instrument inst, CandleSeries series)
    {
        List<Bar> rows = [];
        using StreamReader reader = new(path);
        string? line;
        bool header = true;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (header)
            {
                header = false;
                if (!char.IsDigit(line[0]))
                {
                    continue;
                }
            }

            string[] parts = line.Split(',');
            if (parts.Length < 6)
            {
                continue;
            }

            long ms = long.Parse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture);
            Price open = inst.MakePrice(decimal.Parse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture));
            Price high = inst.MakePrice(decimal.Parse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture));
            Price low = inst.MakePrice(decimal.Parse(parts[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture));
            Price close = inst.MakePrice(decimal.Parse(parts[4].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture));
            Quantity volume = inst.MakeQuantity(decimal.Parse(parts[5].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture));
            UnixNanos ts = new(ms * 1_000_000L);
            rows.Add(new Bar(series, open, high, low, close, volume, ts, ts));
        }

        rows.Sort((a, b) => a.EventTime.CompareTo(b.EventTime));
        return rows;
    }

    private static List<FundingRateUpdate> LoadFunding(string path, MarketKey key)
    {
        List<FundingRateUpdate> rows = [];
        using StreamReader reader = new(path);
        string? line;
        bool header = true;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (header)
            {
                header = false;
                if (!char.IsDigit(line[0]))
                {
                    continue;
                }
            }

            string[] parts = line.Split(',');
            if (parts.Length < 2)
            {
                continue;
            }

            long ms = long.Parse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture);
            decimal rate = decimal.Parse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);
            UnixNanos ts = new(ms * 1_000_000L);
            rows.Add(new FundingRateUpdate(key, rate, ts.AddNanos(EightHoursNanos), ts, ts));
        }

        rows.Sort((a, b) => a.EventTime.CompareTo(b.EventTime));
        return rows;
    }
}
