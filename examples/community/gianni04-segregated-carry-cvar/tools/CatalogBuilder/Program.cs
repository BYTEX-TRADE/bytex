// Writes one BYTEX catalog from the close-stamped CSVs of fetch_data.py and reads everything back.
// usage: CatalogBuilder <is|oos_warm> <data dir>          (catalog goes to <data dir>/catalog_<vault>)
// oos_warm = 2023 (IS data, warm-up) + the OOS window. Every spot key also gets a signal copy of the coin's funding
// (never settled: a CurrencyPair is not a swap). File names inside the archive are random GUIDs.
// EventTime == CreatedTime == bar close / funding settlement. Prints counts only. No binary floating point.
using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

const byte VolumePrecision = 8; // bar volume keeps the source figure; it is not an order quantity

if (args is not [var vault, var dataDir] || vault is not ("is" or "oos_warm"))
{
    Console.Error.WriteLine("usage: CatalogBuilder <is|oos_warm> <data dir>");
    return 2;
}

DateTime boundary = Utc("2024-01-01T00:00:00Z");
DateTime from = Utc(vault == "is" ? "2021-01-01T00:00:00Z" : "2023-01-01T00:00:00Z");
DateTime to = vault == "is" ? boundary : Utc("2026-12-29T00:00:00Z");
string[] sources = vault == "is" ? ["is"] : ["is", "oos"];

string catalogPath = Path.GetFullPath(Path.Combine(dataDir, "catalog_" + vault));
if (Directory.Exists(catalogPath) && Directory.EnumerateFileSystemEntries(catalogPath).Any())
{
    Console.Error.WriteLine($"catalog directory is not empty: {catalogPath}");
    return 1;
}

List<(string Coin, bool IsPerp, Instrument Instrument)> table = CarryInstruments.All().ToList();
Directory.CreateDirectory(catalogPath);
MarketArchive catalog = new(catalogPath);
await catalog.WriteInstrumentsAsync(table.Select(t => t.Instrument));

Dictionary<CandleSeries, List<Bar>> written = [];
Dictionary<Bytex.Core.Model.Identifiers.MarketKey, List<FundingRateUpdate>> rates = [];
foreach ((string coin, bool isPerp, Instrument instrument) in table)
{
    CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last), CandleOrigin.Provider);
    List<Bar> bars = LoadBars($"{coin.ToLowerInvariant()}_{(isPerp ? "perp" : "spot")}_1h.csv", series, instrument);
    await catalog.WriteBarsAsync(bars);
    written.Add(series, bars);
    Console.WriteLine($"{vault} {series}: {bars.Count} bars");
    List<FundingRateUpdate> funding = LoadFunding($"{coin.ToLowerInvariant()}_funding.csv", instrument);
    await catalog.WriteFundingRatesAsync(funding);
    rates.Add(instrument.Id, funding);
    Console.WriteLine($"{vault} {instrument.Id} funding{(isPerp ? "" : " (signal copy)")}: {funding.Count}");
}

// Read back through a fresh instance and compare element by element.
MarketArchive reread = new(catalogPath);
foreach ((CandleSeries series, List<Bar> bars) in written)
{
    if (!(await reread.BarsAsync(series)).SequenceEqual(bars))
    {
        throw new InvalidDataException($"bar read-back differs: {series}");
    }
}

foreach ((var id, List<FundingRateUpdate> funding) in rates)
{
    IReadOnlyList<FundingRateUpdate> stored = await reread.FundingRatesAsync(id);
    if (!stored.SequenceEqual(funding))
    {
        throw new InvalidDataException($"funding read-back differs: {id}");
    }

    if (stored.Any(r => r.EventTime.Value % UnixNanos.NanosPerHour != 0 || r.CreatedTime != r.EventTime))
    {
        throw new InvalidDataException($"a stored settlement is not exactly on the hour: {id}");
    }
}

if (reread.Instruments().Count != table.Count || table.Any(t =>
    reread.Instrument(t.Instrument.Id) is not { } stored || InstrumentJson.Serialize(stored) != InstrumentJson.Serialize(t.Instrument)))
{
    throw new InvalidDataException("instrument read-back differs");
}

IReadOnlyList<CatalogProblem> problems = reread.Check();
foreach (CatalogProblem problem in problems)
{
    Console.Error.WriteLine($"{problem.Kind} {problem.Key} {problem.File}: {problem.Detail}");
}

Console.WriteLine($"{vault}: verified {written.Values.Sum(b => b.Count)} bars, {rates.Values.Sum(r => r.Count)} funding, Check() problems: {problems.Count} -> {catalogPath}");
return problems.Count == 0 ? 0 : 1;

static DateTime Utc(string text) => DateTime.ParseExact(text, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

static UnixNanos Nanos(DateTime time) => UnixNanos.FromMilliseconds(new DateTimeOffset(time).ToUnixTimeMilliseconds());

// Rows of one CSV across the vault's sources, limited to the vault's time window. Errors name file and line only.
IEnumerable<(string Where, DateTime Time, string[] Fields)> Rows(string file, string header, bool isBar)
{
    DateTime previous = DateTime.MinValue;
    foreach (string source in sources)
    {
        string path = Path.Combine(dataDir, "csv_" + source, file);
        int line = 0;
        foreach (string text in File.ReadLines(path))
        {
            line++;
            if (line == 1)
            {
                if (text != header)
                {
                    throw new InvalidDataException($"{path}: unexpected header");
                }

                continue;
            }

            string[] fields = text.Split(',');
            string where = $"{path}:{line}";
            DateTime time = Utc(fields[0]);
            // Bars are close-stamped, so a window holds (from, to]; settlements hold [from, to).
            bool inside = isBar ? time > from && time <= to : time >= from && time < to;
            if (!inside)
            {
                if (vault == "oos_warm" && source == "is")
                {
                    continue;
                }

                throw new InvalidDataException($"{where}: outside the {vault} window");
            }

            if (time <= previous)
            {
                throw new InvalidDataException($"{where}: timestamps must increase");
            }

            previous = time;
            yield return (where, time, fields);
        }
    }
}

static decimal Number(string text, string where) =>
    decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out decimal value)
        ? value
        : throw new InvalidDataException($"{where}: not a decimal");

List<Bar> LoadBars(string file, CandleSeries series, Instrument instrument)
{
    List<Bar> bars = [];
    foreach ((string where, DateTime time, string[] f) in Rows(file, "time,open,high,low,close,base_volume", isBar: true))
    {
        Price Exact(string text)
        {
            decimal value = Number(text, where);
            Price price = instrument.MakePrice(value);
            return price.Value == value ? price : throw new InvalidDataException($"{where}: price is finer than the increment");
        }

        decimal volume = Number(f[5], where);
        Quantity size = new(volume, VolumePrecision);
        if (size.Value != volume)
        {
            throw new InvalidDataException($"{where}: volume is finer than {VolumePrecision} places");
        }

        UnixNanos stamp = Nanos(time);
        bars.Add(new Bar(series, Exact(f[1]), Exact(f[2]), Exact(f[3]), Exact(f[4]), size, stamp, stamp));
    }

    return bars.Count > 0 ? bars : throw new InvalidDataException($"no bar in {file}");
}

List<FundingRateUpdate> LoadFunding(string file, Instrument instrument)
{
    List<FundingRateUpdate> list = [];
    foreach ((string where, DateTime time, string[] f) in Rows(file, "time,rate,raw_time_ms,interval_hours", isBar: false))
    {
        if (time.Ticks % TimeSpan.TicksPerHour != 0)
        {
            throw new InvalidDataException($"{where}: settlement is not exactly on the hour");
        }

        UnixNanos stamp = Nanos(time);
        list.Add(new FundingRateUpdate(instrument.Id, Number(f[1], where), null, stamp, stamp));
    }

    return list.Count > 0 ? list : throw new InvalidDataException($"no funding in {file}");
}
