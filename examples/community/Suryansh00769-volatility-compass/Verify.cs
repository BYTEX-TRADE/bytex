#:project ../../../src/Bytex.Data/Bytex.Data.csproj
#:property PublishAot=false

// Independent reference calculation for the pinned four-hour replay. No document or indicator code.
using System.Globalization;
using System.Text.Json.Nodes;
using Bytex.Core.Model.Data;
using Bytex.Data;

var (suffix, expectedBars, file) = args switch
{
    [] => ("", 8766, "result.json"),
    ["--holdout"] => ("-holdout", 2004, "holdout-result.json"),
    ["--check"] => ("-check", 731, "check-result.json"),
    ["--audit"] => ("-audit", 4365, "audit-result.json"),
    ["--early"] => ("-early", 4026, "early-result.json"),
    _ => throw new ArgumentException("Expected no arguments, --holdout, --audit, --check or --early."),
};
string submitted = "examples/community/Suryansh00769-volatility-compass/" + file;
var result = ReadReport($"reports/community-volatility-compass{suffix}/result.json");
var bars = await new MarketArchive("./catalog-volatility-compass" + suffix)
    .BarsAsync(CandleSeries.Parse("bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider"));
var fills = result["fills"]!.AsArray();
int next = 0, setups = 0, eligible = 0;
decimal cash = 10000m, fees = 0m, atr = 0m;

// Fixed-fill stress scenario: 20 bps fees plus 5 bps adverse execution per side.
decimal stressedCash = cash;
void CheckFill(int index, string side, decimal price, decimal quantity)
{
    decimal fee = decimal.Round(price * quantity * 0.001m, 8);
    var fill = next < fills.Count ? fills[next] : null;
    if (fill is null || fill["eventTime"]!.GetValue<long>() != bars[index].EventTime.Value ||
        fill["side"]!.GetValue<string>() != side ||
        decimal.Parse(fill["lastPx"]!.ToString(), CultureInfo.InvariantCulture) != price ||
        decimal.Parse(fill["lastQty"]!.ToString(), CultureInfo.InvariantCulture) != quantity ||
        decimal.Parse(fill["commission"]!.ToString().Split(' ')[0], CultureInfo.InvariantCulture) != fee)
    {
        throw new InvalidDataException($"Mismatch at fill {next + 1}, bar {index}, expected {side} {quantity} at {price}.");
    }

    cash += (side == "buy" ? -price : price) * quantity - fee;
    decimal stressedPrice = price * (side == "buy" ? 1.0005m : 0.9995m);
    stressedCash += (side == "buy" ? -1.002m : 0.998m) * stressedPrice * quantity;
    fees += fee;
    next++;
}

// Compare disjoint sets of candles directly, without slopes or a combined range.
decimal High(int start) => Enumerable.Range(start, 6).Max(j => bars[j].High.Value);
decimal Low(int first) => Enumerable.Range(first, 6).Min(j => bars[j].Low.Value);
decimal entry = 0, quantity = 0, floor = 0, stop = 0;
int opened = -1;
for (int i = 0; i < bars.Count; i++)
{
    var bar = bars[i];
    decimal high = bar.High.Value, low = bar.Low.Value, close = bar.Close.Value;
    decimal previous = i == 0 ? close : bars[i - 1].Close.Value;
    decimal range = Math.Max(high, previous) - Math.Min(low, previous);
    atr += (range - atr) / Math.Min(14, i + 1);
    if (i < 13)
    {
        continue;
    }

    decimal priorLow = Low(i - 6);
    decimal outerHigh = High(i - 12);
    bool signal = High(i - 6) < outerHigh && priorLow > Low(i - 12)
        && low > priorLow && close > outerHigh;
    if (signal)
    {
        setups++;
    }

    if (opened >= 0)
    {
        // A stop resting before this candle gets priority over a time exit at the close.
        if (low <= stop || i - opened == 84)
        {
            decimal exit = low <= stop ? Math.Min(bar.Open.Value, stop) : decimal.Round((close + low) / 2m, 2);
            CheckFill(i, "sell", exit, quantity);
            opened = -1;
            eligible = i + (low <= stop ? 6 : 7); // A close-time sale is observed on the next frame.
        }
        else if (stop > floor || close - entry >= entry - floor)
        {
            stop = Math.Max(stop, decimal.Round(close - 3m * atr, 2));
        }
    }
    else if (signal && i >= eligible)
    {
        floor = stop = priorLow;
        decimal size = Math.Min(cash * 0.0025m / (high - floor), cash * 0.20m / high);
        quantity = decimal.Floor(size * 1_000_000m) / 1_000_000m;
        entry = decimal.Round((high + close) / 2m, 2);
        CheckFill(i, "buy", entry, quantity);
        opened = i;
    }
}

var summary = result["currencies"]!.AsArray().Single(c => c!["currency"]!.ToString() == "USDT")!;
if (bars.Count != expectedBars || next != fills.Count || opened >= 0 ||
    summary["endingBalance"]!.GetValue<decimal>() != cash || summary["totalCommissions"]!.GetValue<decimal>() != fees)
{
    throw new InvalidDataException("Unexpected coverage, open position, fill count, fees or balance.");
}

if (!JsonNode.DeepEquals(ReadReport(submitted), result))
{
    throw new InvalidDataException("Replay differs from the submitted report outside the three wall-clock fields.");
}

Console.WriteLine($"Found {setups} setups and matched {next} fills, {fees} USDT fees and {cash} USDT ending cash. Reports agree.");

Console.WriteLine($"Stressed net P&L at recorded sizes: {stressedCash - 10000m:F2} USDT.");

static JsonObject ReadReport(string path)
{
    var report = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
    report.Remove("runStarted");
    report.Remove("runFinished");
    report.Remove("elapsedSeconds");
    return report;
}
