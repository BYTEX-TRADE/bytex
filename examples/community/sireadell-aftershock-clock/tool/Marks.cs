using System.Globalization;
using Bytex.Core.Model.Data;
using Bytex.Data;

namespace Sireadell.AftershockClock.Tool;

/// <summary>
/// The pass marks of the frozen notes. Marks 1 and 2 are counted on the candles alone. A shock is a candle whose high
/// minus low is at least a multiple of the 168-hour Wilder ATR, the current candle included.
/// </summary>
internal static class Marks
{
    private static readonly string[] Sets = ["steps 3 9 27 81 (submitted)", "even steps 12 24 36 48", "shock size 4", "shock size 6", "step ratio 2", "step ratio 4"];
    private static readonly int[] Edges = [3, 9, 27, 81];

    public static int Run(Dictionary<string, string> options)
    {
        string root = options.GetValueOrDefault("reports") ?? throw new ArgumentException("--reports is required.");
        string catalog = options.GetValueOrDefault("catalog") ?? throw new ArgumentException("--catalog is required.");
        string[] coins = ["BTC", "ETH"];
        bool clustering = true;
        bool shape = true;
        bool value = true;
        bool timing = true;
        List<string> found = [];
        foreach (string coin in coins)
        {
            List<Bar> bars = Load(catalog, coin);
            bool[] shocks = Shocks(bars, 5m);
            int count = shocks.Count(s => s);
            double rate = count / (double)(bars.Count - 167);
            double[] excess = new double[3];
            double first = 0;
            int used = 0;
            double[] per = new double[3];
            for (int i = 0; i + Edges[3] < bars.Count; i++)
            {
                if (!shocks[i])
                {
                    continue;
                }

                used++;
                for (int w = 0; w < 3; w++)
                {
                    for (int k = Edges[w] + 1; k <= Edges[w + 1]; k++)
                    {
                        per[w] += shocks[i + k] ? 1 : 0;
                    }
                }
            }

            for (int w = 0; w < 3; w++)
            {
                per[w] /= used;
                excess[w] = per[w] - (rate * (Edges[w + 1] - Edges[w]));
            }

            first = per[0] / (Edges[1] - Edges[0]) / rate;
            double mean = excess.Average();
            clustering &= first >= 3;
            shape &= excess.All(x => x >= mean / 2 && x <= mean * 2);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{coin}: {bars.Count} candles, {count} shocks, {100 * rate:0.000} % of hours; rate 3 to 9 hours after a shock is {first:0.00} times average"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{coin}: later shocks per shock in 3-9, 9-27, 27-81 h: {per[0]:0.000}, {per[1]:0.000}, {per[2]:0.000}; above the background: {excess[0]:0.000}, {excess[1]:0.000}, {excess[2]:0.000}; allowed {mean / 2:0.000} to {mean * 2:0.000}"));

            string arms = "aftershock-" + coin.ToLowerInvariant();
            Outcome[] o = new Outcome[Sets.Length];
            for (int i = 0; i < Sets.Length; i++)
            {
                o[i] = Results.Read(root, arms, i);
                Print(coin, Sets[i], o[i]);
            }

            Print(coin, "market orders (stress)", Results.Read(root, "aftershock-market-" + coin.ToLowerInvariant(), 0));
            decimal exposure = Exposure(Path.Combine(root, arms + "-000", "result.json"), bars);
            (decimal mixReturn, decimal mixDrawdown) = Mix(bars, exposure);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{coin} constant holding of {100 * exposure:0.0} % (control B, no fees): return {mixReturn:0.00} %, drawdown {mixDrawdown:0.00} %"));
            value &= o[0].Drawdown <= 0.85m * mixDrawdown;
            timing &= o[0].Return / o[0].Drawdown > o[1].Return / o[1].Drawdown;
            found.Add(string.Create(CultureInfo.InvariantCulture, $"{coin} return/drawdown {o[0].Return / o[0].Drawdown:0.000} against {o[1].Return / o[1].Drawdown:0.000}"));
        }

        Console.WriteLine();
        Mark(1, clustering, "shocks 3 to 9 hours after a shock at least 3 times the average rate, both coins");
        Mark(2, shape, "excess shocks in each of the three windows between half and twice their mean, both coins");
        Mark(3, value, "maximum drawdown at least 15 % below the constant holding, both coins");
        Mark(4, timing, "return over drawdown above even steps, both coins: " + string.Join("; ", found));
        return 0;
    }

    private static List<Bar> Load(string path, string coin)
    {
        CandleSeries series = CandleSeries.Parse($"bx-candle:v2/BINANCE/{coin}USDT/hour/1/last/provider");
        List<Bar> bars = [];
        IAsyncEnumerator<Bar> stream = new MarketArchive(path).StreamBarsAsync(series).GetAsyncEnumerator();
        try
        {
            while (stream.MoveNextAsync().AsTask().GetAwaiter().GetResult())
            {
                bars.Add(stream.Current);
            }
        }
        finally
        {
            stream.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        return bars.Count > 200 ? bars : throw new InvalidOperationException($"The catalog has too few {series} candles.");
    }

    private static bool[] Shocks(List<Bar> bars, decimal size)
    {
        bool[] shocks = new bool[bars.Count];
        decimal atr = 0m;
        for (int i = 0; i < bars.Count; i++)
        {
            decimal range = bars[i].High.Value - bars[i].Low.Value;
            decimal previous = i == 0 ? bars[i].Open.Value : bars[i - 1].Close.Value;
            decimal trueRange = Math.Max(range, Math.Max(Math.Abs(bars[i].High.Value - previous), Math.Abs(bars[i].Low.Value - previous)));
            atr = i < 168 ? atr + ((trueRange - atr) / (i + 1)) : atr + ((trueRange - atr) / 168m);
            shocks[i] = i >= 167 && range >= size * atr;
        }

        return shocks;
    }

    private static decimal Exposure(string path, List<Bar> bars)
    {
        using System.Text.Json.JsonDocument file = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        var fills = file.RootElement.GetProperty("fills").EnumerateArray().Select(f => (
            At: f.GetProperty("eventTime").GetInt64(),
            Sign: f.GetProperty("side").GetString() == "buy" ? 1m : -1m,
            Qty: decimal.Parse(f.GetProperty("lastQty").GetString()!, CultureInfo.InvariantCulture),
            Px: decimal.Parse(f.GetProperty("lastPx").GetString()!, CultureInfo.InvariantCulture),
            Fee: decimal.Parse(f.GetProperty("commission").GetString()!.Split(' ')[0], CultureInfo.InvariantCulture))).ToList();
        decimal cash = 100000m;
        decimal coin = 0m;
        decimal sum = 0m;
        int next = 0;
        foreach (Bar bar in bars)
        {
            while (next < fills.Count && fills[next].At <= bar.EventTime.Value)
            {
                var f = fills[next++];
                coin += f.Sign * f.Qty;
                cash -= (f.Sign * f.Qty * f.Px) + f.Fee;
            }

            sum += coin * bar.Close.Value / (cash + (coin * bar.Close.Value));
        }

        return sum / bars.Count;
    }

    private static (decimal Return, decimal Drawdown) Mix(List<Bar> bars, decimal weight)
    {
        decimal equity = 1m;
        decimal peak = 1m;
        decimal worst = 0m;
        for (int i = 1; i < bars.Count; i++)
        {
            equity *= 1m + (weight * ((bars[i].Close.Value / bars[i - 1].Close.Value) - 1m));
            peak = Math.Max(peak, equity);
            worst = Math.Max(worst, 1m - (equity / peak));
        }

        return (100m * (equity - 1m), 100m * worst);
    }

    private static void Print(string coin, string name, Outcome o) => Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{coin} {name,-28} return {o.Return,8:0.00} %  drawdown {o.Drawdown:0.00} %  closed trades {o.Trades.Count,3}  fees {o.Fees:0} USDT"));

    private static void Mark(int number, bool passed, string text) => Console.WriteLine($"{(passed ? "PASS" : "FAIL")} mark {number}: {text}");
}
