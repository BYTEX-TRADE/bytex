using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Sireadell.ThereAndBack.Tool;

/// <summary>Builds the catalog of a run from <see cref="Archive"/>: daily candles of the first coins of a ranking.</summary>
public static class Binance
{
    public const long Day = 86_400_000_000_000L;

    public static readonly Venue Venue = new("BINANCE");

    public static MarketKey Key(string code) => new(new Symbol(code + "USDT"), Venue);

    public static CandleSeries Series(string code) => new(Key(code), new SamplingRule(1, SamplingMethod.Day, PriceType.Last));

    public static int Run(Dictionary<string, string> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string[] coins = Ranking.Top(Program.Need(options, "list"), Program.Number(options, "top", 10));
        DateOnly from = Program.Date(options, "from");
        DateOnly to = Program.Date(options, "to");
        string ended = options.GetValueOrDefault("ended", "last");
        if (ended is not ("last" or "zero"))
        {
            throw new ArgumentException("--ended is last or zero.");
        }

        string[] follow = options.GetValueOrDefault("follow", "").Split('=');
        MarketArchive catalog = NewCatalog(Program.Need(options, "catalog"));
        using Archive archive = new(Program.Need(options, "out"), options.GetValueOrDefault("base"));
        SortedDictionary<int, (DayCandle[] Candles, string Note, List<MonthFile> Files)> read = [];
        Lock guard = new();
        Parallel.ForEachAsync(Enumerable.Range(0, coins.Length), new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, _) =>
        {
            List<MonthFile> files = await Files(archive, coins[i], from, to);
            (DayCandle[] candles, string note) = Series(files, from, to);
            if (candles.Length == 0 || candles[0].Day != from)
            {
                throw new InvalidOperationException($"{coins[i]} has no candle on {from:yyyy-MM-dd}.");
            }

            if (follow.Length == 2 && follow[0] == coins[i])
            {
                List<MonthFile> next = await Files(archive, follow[1], candles[^1].Day.AddDays(1), to);
                candles = Follow(candles, Series(next, candles[^1].Day.AddDays(1), to).Candles);
                note += $", then {follow[1]} one for one";
                files.AddRange(next);
            }

            if (candles[^1].Day < to && ended == "zero")
            {
                candles = [.. candles, Worthless(candles)];
                note += ", then worth nothing";
            }

            lock (guard)
            {
                read[i] = (candles, note, files);
            }
        }).GetAwaiter().GetResult();

        List<string> manifest = [];
        foreach ((int i, (DayCandle[] candles, string note, List<MonthFile> files)) in read)
        {
            CurrencyPair pair = Pair(coins[i], candles.Max(c => c.Decimals.Price), candles.Max(c => c.Decimals.Size));
            catalog.WriteInstrumentsAsync([pair]).GetAwaiter().GetResult();
            catalog.WriteBarsAsync([.. candles.Select(c => ToBar(pair, c))]).GetAwaiter().GetResult();
            manifest.AddRange(files.Select(f => $"{f.Sha256}  {f.Name}"));
            Program.Print($"{coins[i],-6} {candles.Length} daily candles, {candles[0].Day:yyyy-MM-dd} to {candles[^1].Day:yyyy-MM-dd}{note}, fingerprint {Print(candles.Select(Text))}");
        }

        Program.Print($"{manifest.Count} monthly files match Binance's SHA-256, list fingerprint {Print(manifest)}; catalog written to {catalog.RootPath}");
        return 0;
    }

    /// <summary>A catalog that is not there yet. Writing into an old one would add every candle a second time.</summary>
    public static MarketArchive NewCatalog(string path) => Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any()
        ? throw new InvalidOperationException($"{path} already holds a catalog. Delete it first, or name another folder.")
        : new MarketArchive(path);

    private static async Task<List<MonthFile>> Files(Archive archive, string code, DateOnly from, DateOnly to)
    {
        List<MonthFile> files = [];
        for (DateOnly month = new(from.Year, from.Month, 1); month <= to; month = month.AddMonths(1))
        {
            // The first month without a file is the end of the coin's market.
            if (await archive.Month(code + "USDT", month) is not { } file)
            {
                if (files.Count > 0)
                {
                    break;
                }

                continue;
            }

            files.Add(file);
        }

        return files;
    }

    /// <summary>
    /// The candles of a period in order. They stop where two or more days in a row are missing, because Binance has given
    /// the name of a dead coin to a new one after such a gap (LUNA, May 2022).
    /// </summary>
    private static (DayCandle[] Candles, string Note) Series(IEnumerable<MonthFile> files, DateOnly from, DateOnly to)
    {
        DayCandle[] all = [.. files.SelectMany(f => f.Candles).Where(c => c.Day >= from && c.Day <= to).OrderBy(c => c.Day)];
        for (int i = 1; i < all.Length; i++)
        {
            int step = all[i].Day.DayNumber - all[i - 1].Day.DayNumber;
            if (step == 0)
            {
                throw new InvalidOperationException($"Two candles carry the same day, {all[i].Day:yyyy-MM-dd}.");
            }

            if (step > 2)
            {
                return (all[..i], $" (market ended, {all.Length - i} later candles under the same name not used)");
            }
        }

        return (all, all.Length > 0 && all[^1].Day < to ? " (market ended)" : "");
    }

    /// <summary>The successor's candles behind the coin's own. On days between, flat candles without volume stand in, so nothing trades.</summary>
    public static DayCandle[] Follow(IReadOnlyList<DayCandle> own, IReadOnlyList<DayCandle> next)
    {
        ArgumentNullException.ThrowIfNull(own);
        ArgumentNullException.ThrowIfNull(next);
        DayCandle last = own[^1];
        List<DayCandle> all = [.. own];
        for (DateOnly day = last.Day.AddDays(1); next.Count > 0 && day < next[0].Day; day = day.AddDays(1))
        {
            all.Add(last with { Day = day, Open = last.Close, High = last.Close, Low = last.Close, Volume = 0m, Turnover = 0m });
        }

        return [.. all, .. next];
    }

    /// <summary>One more day on which the coin falls to its smallest price.</summary>
    public static DayCandle Worthless(IReadOnlyList<DayCandle> candles)
    {
        ArgumentNullException.ThrowIfNull(candles);
        DayCandle last = candles[^1];
        decimal least = Step(candles.Max(c => c.Decimals.Price));
        return last with { Day = last.Day.AddDays(1), Open = last.Close, High = last.Close, Low = least, Close = least };
    }

    /// <summary>
    /// A coin's spot market. Price and lot steps are the finest that its own candles show, since the archive has no list
    /// of past ones. The fee is set in the run file.
    /// </summary>
    public static CurrencyPair Pair(string code, int priceDecimals, int sizeDecimals) => new(new InstrumentSpec
    {
        Id = Key(code),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currency.FromCode(code),
        PricePrecision = (byte)priceDecimals,
        SizePrecision = (byte)sizeDecimals,
        PriceIncrement = new Price(Step(priceDecimals), (byte)priceDecimals),
        SizeIncrement = new Quantity(Step(sizeDecimals), (byte)sizeDecimals),
        MinQuantity = new Quantity(Step(sizeDecimals), (byte)sizeDecimals),
        MakerFee = 0.0015m,
        TakerFee = 0.0015m,
    });

    /// <summary>A candle is stamped at the end of its day, which is how the Engine reads a time bar.</summary>
    public static Bar ToBar(Instrument pair, DayCandle c)
    {
        ArgumentNullException.ThrowIfNull(pair);
        UnixNanos at = new((c.Day.DayNumber - DateOnly.FromDateTime(DateTime.UnixEpoch).DayNumber + 1L) * Day);
        Price Exact(decimal value) => pair.MakePrice(value) is var price && price.Value == value
            ? price
            : throw new InvalidOperationException($"{pair.Id}: price {value} has more decimals than its market.");
        return new Bar(new CandleSeries(pair.Id, new SamplingRule(1, SamplingMethod.Day, PriceType.Last)), Exact(c.Open), Exact(c.High), Exact(c.Low), Exact(c.Close), pair.MakeQuantity(c.Volume), at, at);
    }

    private static decimal Step(int decimals) => new(1, 0, 0, false, (byte)decimals);

    private static string Text(DayCandle c) => string.Create(CultureInfo.InvariantCulture, $"{c.Day:yyyy-MM-dd},{c.Open:G29},{c.High:G29},{c.Low:G29},{c.Close:G29},{c.Volume:G29}");

    private static string Print(IEnumerable<string> lines) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))))[..16];
}
