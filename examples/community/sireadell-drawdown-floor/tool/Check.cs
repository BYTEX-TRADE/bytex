using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Data;

namespace Sireadell.DrawdownFloor.Tool;

/// <summary>
/// Replays a saved result without the Engine's accounting: cash and coin from the fills alone, valued at each candle's
/// close from the catalog. It then checks three things and prints PASS or FAIL for each:
/// the replayed equity matches the Engine's equity curve, every fill lies inside its candle, and equity never closed
/// more than the floor allows below the best equity of the window before it.
/// </summary>
internal static class Check
{
    private const long Day = 86_400_000_000_000L;

    public static int Run(Dictionary<string, string> options)
    {
        string resultPath = options.GetValueOrDefault("result") ?? throw new ArgumentException("--result is required.");
        string catalogPath = options.GetValueOrDefault("catalog") ?? throw new ArgumentException("--catalog is required.");
        string seriesText = options.GetValueOrDefault("candle-series") ?? throw new ArgumentException("--candle-series is required.");
        decimal floor = decimal.Parse(options.GetValueOrDefault("floor", "0.90"), CultureInfo.InvariantCulture);
        decimal windowDays = decimal.Parse(options.GetValueOrDefault("window-days", "30"), CultureInfo.InvariantCulture);
        decimal tolerance = decimal.Parse(options.GetValueOrDefault("tolerance", "0.01"), CultureInfo.InvariantCulture);
        long window = (long)(windowDays * Day);

        using JsonDocument result = JsonDocument.Parse(File.ReadAllText(resultPath));
        JsonElement root = result.RootElement;
        CandleSeries series = CandleSeries.Parse(seriesText);

        List<Bar> bars = [];
        MarketArchive catalog = new(catalogPath);
        long start = root.GetProperty("backtestStart").GetInt64();
        long end = root.GetProperty("backtestEnd").GetInt64();
        IAsyncEnumerator<Bar> stream = catalog.StreamBarsAsync(series).GetAsyncEnumerator();
        try
        {
            while (stream.MoveNextAsync().AsTask().GetAwaiter().GetResult())
            {
                long at = stream.Current.EventTime.Value;
                if (at >= start && at <= end)
                {
                    bars.Add(stream.Current);
                }
            }
        }
        finally
        {
            stream.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        if (bars.Count == 0)
        {
            throw new InvalidOperationException($"The catalog has no {series} candles inside the result's period.");
        }

        decimal cash = Starting(root, "USDT");
        decimal coin = Starting(root, "BTC");
        decimal startEquity = cash + (coin * bars[0].Open.Value);

        List<(long At, string Side, decimal Qty, decimal Px, decimal Fee)> fills = [];
        foreach (JsonElement fill in root.GetProperty("fills").EnumerateArray())
        {
            string fee = fill.GetProperty("commission").GetString()!;
            fills.Add((fill.GetProperty("eventTime").GetInt64(), fill.GetProperty("side").GetString()!,
                Number(fill.GetProperty("lastQty")), Number(fill.GetProperty("lastPx")),
                decimal.Parse(fee.Split(' ')[0], CultureInfo.InvariantCulture)));
        }

        Dictionary<long, decimal> curve = [];
        foreach (JsonElement point in root.GetProperty("equityCurves").GetProperty("USDT").EnumerateArray())
        {
            curve[point.GetProperty("timestamp").GetInt64()] = Number(point.GetProperty("equity"));
        }

        Dictionary<long, Bar> byTime = bars.ToDictionary(b => b.EventTime.Value);
        int outside = 0;
        foreach ((long at, _, _, decimal px, _) in fills)
        {
            if (!byTime.TryGetValue(at, out Bar bar) || px < bar.Low.Value || px > bar.High.Value)
            {
                outside++;
            }
        }

        LinkedList<(long At, decimal Equity)> best = new();
        decimal worstRatio = decimal.MaxValue;
        long worstAt = 0;
        decimal worstCurveGap = 0m;
        int compared = 0;
        int next = 0;
        decimal exposureSum = 0m;
        foreach (Bar bar in bars)
        {
            long at = bar.EventTime.Value;
            while (next < fills.Count && fills[next].At <= at)
            {
                (_, string side, decimal qty, decimal px, decimal fee) = fills[next++];
                decimal sign = side == "buy" ? 1m : -1m;
                coin += sign * qty;
                cash -= (sign * qty * px) + fee;
            }

            decimal equity = cash + (coin * bar.Close.Value);
            exposureSum += equity > 0m ? coin * bar.Close.Value / equity : 0m;

            // The floor a bar is measured against comes from the bars before it, as the strategy saw it.
            if (best.First is { } peak && peak.Value.Equity > 0m)
            {
                decimal ratio = equity / peak.Value.Equity;
                if (ratio < worstRatio)
                {
                    worstRatio = ratio;
                    worstAt = at;
                }
            }

            while (best.Last is { } last && last.Value.Equity <= equity)
            {
                best.RemoveLast();
            }

            best.AddLast((at, equity));
            while (window > 0 && best.First is { } first && first.Value.At < at - window)
            {
                best.RemoveFirst();
            }

            if (curve.TryGetValue(at, out decimal engine))
            {
                worstCurveGap = Math.Max(worstCurveGap, Math.Abs(engine - equity));
                compared++;
            }
        }

        decimal finalEquity = cash + (coin * bars[^1].Close.Value);
        bool curveOk = compared > 0 && worstCurveGap <= 0.01m;
        bool fillsOk = outside == 0;
        bool floorOk = worstRatio >= floor - tolerance;

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"bars {bars.Count}, fills {fills.Count}, start equity {startEquity:0.00}, replayed end equity {finalEquity:0.00} USDT, average exposure {100m * exposureSum / bars.Count:0.0} %"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{(curveOk ? "PASS" : "FAIL")} equity curve: {compared} points compared, largest gap {worstCurveGap:0.########} USDT"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{(fillsOk ? "PASS" : "FAIL")} fills inside their candle: {fills.Count - outside} of {fills.Count}"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{(floorOk ? "PASS" : "FAIL")} floor: lowest close equity / best of the previous {windowDays} days = {worstRatio:0.0000} at {Stamp(worstAt)} (floor {floor:0.00}, tolerance {tolerance:0.00})"));
        return curveOk && fillsOk && floorOk ? 0 : 1;
    }

    private static decimal Starting(JsonElement root, string currency)
    {
        foreach (JsonElement entry in root.GetProperty("currencies").EnumerateArray())
        {
            if (entry.GetProperty("currency").GetString() == currency)
            {
                return Number(entry.GetProperty("startingBalance"));
            }
        }

        return 0m;
    }

    private static decimal Number(JsonElement value) => value.ValueKind == JsonValueKind.String
        ? decimal.Parse(value.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)
        : value.GetDecimal();

    private static string Stamp(long nanos) => nanos == 0 ? "-" : DateTimeOffset.FromUnixTimeMilliseconds(nanos / 1_000_000).UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
