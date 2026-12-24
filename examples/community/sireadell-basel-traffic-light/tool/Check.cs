using System.Globalization;
using System.Text;
using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Sireadell.BaselTrafficLight.Tool;

/// <summary>
/// Pass mark 1. Works the submitted rule out again from the candles alone (<see cref="Expected"/>) and compares it with
/// the strategy's own daily figures, with every fill in the saved result, and with the Engine's equity curve.
/// </summary>
internal static class Check
{
    public static int Run(Dictionary<string, string> options)
    {
        string resultPath = options.GetValueOrDefault("result") ?? throw new ArgumentException("--result is required.");
        string catalogPath = options.GetValueOrDefault("catalog") ?? throw new ArgumentException("--catalog is required.");
        CandleSeries series = CandleSeries.Parse(options.GetValueOrDefault("candle-series") ?? throw new ArgumentException("--candle-series is required."));
        int window = int.Parse(options.GetValueOrDefault("window", "250"), CultureInfo.InvariantCulture);
        decimal band = decimal.Parse(options.GetValueOrDefault("band", "0.05"), CultureInfo.InvariantCulture);
        int coolOff = int.Parse(options.GetValueOrDefault("cool-off", "10"), CultureInfo.InvariantCulture);

        using JsonDocument result = JsonDocument.Parse(File.ReadAllText(resultPath));
        JsonElement root = result.RootElement;
        MarketArchive catalog = new(catalogPath);
        Instrument instrument = catalog.Instrument(series.MarketKey) ?? throw new InvalidOperationException($"{series.MarketKey} is not in the catalog.");
        UnixNanos start = new(root.GetProperty("backtestStart").GetInt64());
        UnixNanos end = new(root.GetProperty("backtestEnd").GetInt64());
        IReadOnlyList<Bar> bars = catalog.BarsAsync(series, start, end).GetAwaiter().GetResult();
        if (bars.Count == 0)
        {
            throw new InvalidOperationException($"The catalog has no {series} candles inside the result's period.");
        }

        List<Day> days = [.. bars.Select(b => new Day(b.EventTime.Value, b.Open.Value, b.High.Value, b.Low.Value, b.Close.Value))];
        (List<Row> rows, List<Trade> expected) = Expected.Work(
            days, Starting(root), instrument.SizeIncrement.Value, instrument.PriceIncrement.Value, window, band, coolOff);

        bool dailyOk = Daily(rows, bars, series, window);
        bool fillsOk = Fills(root, expected);
        bool curveOk = Curve(root, rows);

        foreach (IGrouping<string, Row> zone in rows.Where(r => r.Weight is not null).GroupBy(r => r.Zone))
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"days decided in zone {zone.Key}: {zone.Count()}"));
        }

        if (options.TryGetValue("daily", out string? path))
        {
            StringBuilder text = new("day,close,forecast,miss,graded,misses,zone,multiplier,weight,equity\n");
            foreach (Row r in rows)
            {
                text.Append(string.Create(CultureInfo.InvariantCulture,
                    $"{Binance.Stamp(new UnixNanos(r.At))},{r.Close},{r.Forecast:0.000000},{(r.Miss ? 1 : 0)},{r.Graded},{r.Misses},{r.Zone},{r.Multiplier:0.00},{r.Weight:0.000000},{r.Equity:0.00}\n"));
            }

            File.WriteAllText(path, text.ToString());
            Console.WriteLine($"daily record written to {path}");
        }

        return dailyOk && fillsOk && curveOk ? 0 : 1;
    }

    /// <summary>The strategy's own forecast, count, zone and weight against the second working, day by day.</summary>
    private static bool Daily(List<Row> rows, IReadOnlyList<Bar> bars, CandleSeries series, int window)
    {
        TrafficLight light = new(new BaselTrafficLightConfig { MarketKey = series.MarketKey, CandleSeries = series, VarWindow = window });
        int same = 0;
        string first = string.Empty;
        for (int i = 0; i < bars.Count; i++)
        {
            Reading reading = light.Add(bars[i].Close.Value);
            Row row = rows[i];
            string zone = reading.Zone switch { Zone.NoRecord => "none", Zone.Green => "green", Zone.Yellow => "yellow", _ => "red" };
            if (Near(reading.Forecast, row.Forecast) && reading.Exceptions == row.Misses && reading.GradedDays == row.Graded &&
                zone == row.Zone && Near(reading.Weight, row.Weight))
            {
                same++;
            }
            else if (first.Length == 0)
            {
                first = $"; first difference on {Binance.Stamp(bars[i].EventTime)}";
            }
        }

        bool ok = same == bars.Count;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} daily forecast, miss count, zone and weight: {same} of {bars.Count} days agree{first}");
        return ok;
    }

    private static bool Near(decimal? a, decimal? b) => (a is null && b is null) || (a is { } x && b is { } y && Math.Abs(x - y) <= 0.000000000001m);

    private static bool Fills(JsonElement root, List<Trade> expected)
    {
        List<Trade> fills = [];
        foreach (JsonElement fill in root.GetProperty("fills").EnumerateArray())
        {
            fills.Add(new Trade(fill.GetProperty("eventTime").GetInt64(), fill.GetProperty("side").GetString() == "buy",
                Number(fill.GetProperty("lastQty")), Number(fill.GetProperty("lastPx"))));
        }

        int same = fills.Zip(expected).TakeWhile(pair => pair.First == pair.Second).Count();
        bool ok = same == fills.Count && same == expected.Count;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} fills (time, side, quantity, price): {same} agree in order, {fills.Count} in the result, {expected.Count} expected");
        if (!ok)
        {
            Console.WriteLine($"     first difference: result {(same < fills.Count ? fills[same].ToString() : "nothing")}, expected {(same < expected.Count ? expected[same].ToString() : "nothing")}");
        }

        return ok;
    }

    private static bool Curve(JsonElement root, List<Row> rows)
    {
        Dictionary<long, decimal> curve = [];
        foreach (JsonElement point in root.GetProperty("equityCurves").GetProperty("USDT").EnumerateArray())
        {
            curve[point.GetProperty("timestamp").GetInt64()] = Number(point.GetProperty("equity"));
        }

        int compared = 0;
        decimal worst = 0m;
        foreach (Row row in rows)
        {
            if (curve.TryGetValue(row.At, out decimal engine))
            {
                compared++;
                worst = Math.Max(worst, Math.Abs(engine - row.Equity));
            }
        }

        bool ok = compared == rows.Count && worst <= 0.01m;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{(ok ? "PASS" : "FAIL")} equity curve: {compared} of {rows.Count} days compared, largest gap {worst:0.########} USDT"));
        return ok;
    }

    private static decimal Starting(JsonElement root)
    {
        foreach (JsonElement entry in root.GetProperty("currencies").EnumerateArray())
        {
            if (entry.GetProperty("currency").GetString() == "USDT")
            {
                return Number(entry.GetProperty("startingBalance"));
            }
        }

        throw new InvalidOperationException("The result has no USDT account.");
    }

    private static decimal Number(JsonElement value) => value.ValueKind == JsonValueKind.String
        ? decimal.Parse(value.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)
        : value.GetDecimal();
}
