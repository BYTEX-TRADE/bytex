// Builds a fresh MarketArchive catalog from the per-day 30 s aggregates of scripts/fetch_data.py, then reads every record
// back and compares it, in order, with the CSVs. EventTime == CreatedTime == grid time T. No binary floating point.
using System.Globalization;
using System.IO.Compression;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

const long NanosPerMicro = 1000;
const long DayMicros = 86_400_000_000;
const long StepMicros = 30_000_000;
DateOnly boundary = new(2024, 1, 1);

Dictionary<string, string> options = [];
for (int i = 0; i + 1 < args.Length; i += 2)
{
    options[args[i]] = args[i + 1];
}

string[] required = ["--agg", "--instrument", "--funding", "--catalog", "--from", "--to"];
if (args.Length != 12 || required.Any(name => !options.ContainsKey(name)))
{
    Console.Error.WriteLine("usage: CatalogBuilder " + string.Join(' ', required.Select(n => n + " <value>")));
    return 2;
}

string agg = Path.GetFullPath(options["--agg"]);
string catalogPath = Path.GetFullPath(options["--catalog"]);
DateOnly from = DateOnly.ParseExact(options["--from"], "yyyy-MM-dd", CultureInfo.InvariantCulture);
DateOnly to = DateOnly.ParseExact(options["--to"], "yyyy-MM-dd", CultureInfo.InvariantCulture);

// Firewall: the agg folder names the vault, and the dates must belong to it.
string vault = Path.GetFileName(Path.TrimEndingDirectorySeparator(agg));
if (from > to || !(vault == "is" && to < boundary || vault == "oos" && from >= boundary))
{
    throw new InvalidDataException($"firewall: {from:O}..{to:O} is not allowed for vault '{vault}'");
}

if (Directory.Exists(catalogPath) && Directory.EnumerateFileSystemEntries(catalogPath).Any())
{
    throw new InvalidDataException($"catalog directory is not empty: {catalogPath}");
}

List<DateOnly> days = [];
for (DateOnly day = from; day <= to; day = day.AddDays(1))
{
    bool book = File.Exists(BookFile(day));
    if (book != File.Exists(TradeFile(day)))
    {
        throw new InvalidDataException($"{day:O} has only one of the two aggregate files");
    }

    if (book)
    {
        days.Add(day);
    }
}

if (days.Count == 0)
{
    throw new InvalidDataException("no aggregate day in the range");
}

Instrument instrument = InstrumentJson.Deserialize(File.ReadAllText(options["--instrument"]));
MarketKey id = instrument.Id;
List<FundingRateUpdate> funding = LoadFunding(options["--funding"]);

Directory.CreateDirectory(catalogPath);
MarketArchive catalog = new(catalogPath);
await catalog.WriteInstrumentsAsync([instrument]);

long trades = 0, books = 0;
foreach (DateOnly day in days)
{
    List<TradeTick> ticks = LoadTrades(day);
    List<OrderBookDepth> depth = LoadDepth(day);
    await catalog.WriteTradeTicksAsync(ticks);
    await catalog.WriteOrderBookDepthAsync(depth);
    trades += ticks.Count;
    books += depth.Count;
    Console.WriteLine($"wrote {day:O}: {depth.Count} depth, {ticks.Count} trades");
}

await catalog.WriteFundingRatesAsync(funding);

// Read back through a fresh instance and compare element by element, so a reorder inside one timestamp fails.
MarketArchive reread = new(catalogPath);
await using (IAsyncEnumerator<TradeTick> stored = reread.StreamTradeTicksAsync(id).GetAsyncEnumerator())
await using (IAsyncEnumerator<OrderBookDepth> storedDepth = reread.StreamOrderBookDepthAsync(id).GetAsyncEnumerator())
{
    foreach (DateOnly day in days)
    {
        foreach (TradeTick expected in LoadTrades(day))
        {
            if (!await stored.MoveNextAsync() || stored.Current != expected)
            {
                throw new InvalidDataException($"trade read-back differs on {day:O} at {expected.TradeId}");
            }
        }

        foreach (OrderBookDepth expected in LoadDepth(day))
        {
            if (!await storedDepth.MoveNextAsync() || !expected.Equals(storedDepth.Current))
            {
                throw new InvalidDataException($"depth read-back differs on {day:O} at sequence {expected.Sequence}");
            }
        }

        // The list reader sorts everything it read; it has to keep the tie order too.
        UnixNanos start = Nanos(Midnight(day) + StepMicros), end = Nanos(Midnight(day) + DayMicros);
        if (!(await reread.TradeTicksAsync(id, start, end)).SequenceEqual(LoadTrades(day)))
        {
            throw new InvalidDataException($"list read of trades differs on {day:O}");
        }
    }

    if (await stored.MoveNextAsync() || await storedDepth.MoveNextAsync())
    {
        throw new InvalidDataException("the catalog holds more records than the aggregates");
    }
}

if (!(await reread.FundingRatesAsync(id)).SequenceEqual(funding))
{
    throw new InvalidDataException("funding read-back differs");
}

IReadOnlyList<CatalogProblem> problems = reread.Check();
foreach (CatalogProblem problem in problems)
{
    Console.Error.WriteLine($"{problem.Kind} {problem.Key} {problem.File}: {problem.Detail}");
}

Console.WriteLine($"verified {days.Count} days: {books} depth, {trades} trades, {funding.Count} funding, Check() problems: {problems.Count}");
return problems.Count == 0 ? 0 : 1;

string BookFile(DateOnly day) => Path.Combine(agg, $"book_{day:yyyy-MM-dd}.csv.gz");

string TradeFile(DateOnly day) => Path.Combine(agg, $"trades_{day:yyyy-MM-dd}.csv.gz");

static long Midnight(DateOnly day) =>
    new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeMilliseconds() * 1000;

static UnixNanos Nanos(long micros) => new(checked(micros * NanosPerMicro));

static IEnumerable<string[]> Rows(string path)
{
    using GZipStream gzip = new(File.OpenRead(path), CompressionMode.Decompress);
    using StreamReader reader = new(gzip);
    reader.ReadLine();
    while (reader.ReadLine() is { } line)
    {
        yield return line.Split(',');
    }
}

// Price and Quantity round to their precision, so a value that would be changed is refused here.
static decimal Exact(string text, byte precision)
{
    decimal value = decimal.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
    return decimal.Round(value, precision) == value ? value : throw new InvalidDataException($"{text} exceeds {precision} decimals");
}

long GridTime(string text, DateOnly day, long previous)
{
    long t = long.Parse(text, CultureInfo.InvariantCulture);
    long offset = t - Midnight(day);
    return offset is > 0 and <= DayMicros && offset % StepMicros == 0 && t >= previous
        ? t
        : throw new InvalidDataException($"{day:O}: bad grid time {t}");
}

List<TradeTick> LoadTrades(DateOnly day)
{
    List<TradeTick> result = [];
    long previous = 0;
    foreach (string[] f in Rows(TradeFile(day)))
    {
        previous = GridTime(f[0], day, previous);
        AggressorSide side = f[2] switch
        {
            "buy" => AggressorSide.Buyer,
            "sell" => AggressorSide.Seller,
            _ => throw new InvalidDataException($"unknown side {f[2]}"),
        };
        result.Add(new TradeTick(id, new Price(Exact(f[3], instrument.PricePrecision), instrument.PricePrecision),
            new Quantity(Exact(f[4], instrument.SizePrecision), instrument.SizePrecision), side, new TradeId(f[1]),
            Nanos(previous), Nanos(previous)));
    }

    return result;
}

List<OrderBookDepth> LoadDepth(DateOnly day)
{
    List<OrderBookDepth> result = [];
    long previous = 0;
    foreach (string[] f in Rows(BookFile(day)))
    {
        long t = GridTime(f[0], day, previous + 1);
        previous = t;
        List<BookLevel> asks = [], bids = [];
        for (int column = 3; column + 3 < f.Length; column += 4)
        {
            Add(asks, f[column], f[column + 1]);
            Add(bids, f[column + 2], f[column + 3]);
        }

        result.Add(new OrderBookDepth(id, bids, asks, RecordFlags.Snapshot, (ulong)(t / 1_000_000), Nanos(t), Nanos(t)));
    }

    return result;

    void Add(List<BookLevel> side, string price, string size)
    {
        if (price.Length > 0)
        {
            side.Add(new BookLevel(new Price(Exact(price, instrument.PricePrecision), instrument.PricePrecision),
                new Quantity(Exact(size, instrument.SizePrecision), instrument.SizePrecision)));
        }
    }
}

List<FundingRateUpdate> LoadFunding(string path)
{
    Dictionary<long, decimal> rates = File.ReadLines(path).Skip(1).Select(line => line.Split(','))
        .ToDictionary(f => long.Parse(f[0], CultureInfo.InvariantCulture),
            f => decimal.Parse(f[1], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture));
    List<FundingRateUpdate> result = [];
    foreach (DateOnly day in days)
    {
        foreach (int hour in (int[])[0, 8, 16])
        {
            long ms = (Midnight(day) / 1000) + (hour * 3_600_000L);
            if (!rates.TryGetValue(ms, out decimal rate))
            {
                throw new InvalidDataException($"funding missing for {day:O} {hour:00}:00 UTC");
            }

            result.Add(new FundingRateUpdate(id, rate, null, UnixNanos.FromMilliseconds(ms), UnixNanos.FromMilliseconds(ms)));
        }
    }

    return result;
}
