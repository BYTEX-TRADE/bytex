#:project ../../../src/Bytex.Data/Bytex.Data.csproj
#:property PublishAot=false

// Independent reference calculation for the pinned four-hour replay. No document or indicator code.
using System.Globalization;
using System.Text.Json.Nodes;
using Bytex.Core.Model.Data;
using Bytex.Data;

const string Submitted = "examples/community/Suryansh00769-counterweight/result.json";
const string Replay = "reports/community-counterweight/result.json";
var result = ReadReport(Replay);
var bars = await new MarketArchive("./catalog-counterweight")
    .BarsAsync(CandleSeries.Parse("bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider"));
var fills = result["fills"]!.AsArray();
int next = 0, setups = 0, eligible = 0;
decimal cash = 10000m, fees = 0m, atr = 0m;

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
    fees += fee;
    next++;
}

// Sign raw base volume by the close-to-close move. Do not compute cumulative OBV.
decimal Flow(int i) => Math.Sign(bars[i].Close.Value - bars[i - 1].Close.Value) * bars[i].Volume.Value;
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
    decimal priorHigh = Enumerable.Range(i - 6, 6).Max(j => bars[j].High.Value);
    decimal deficit = Enumerable.Range(i - 6, 6).Sum(Flow);
    // Require a full week of completed closes, including this close.
    bool aboveWeeklyMean = i >= 41 &&
        close > Enumerable.Range(i - 41, 42).Average(j => bars[j].Close.Value);
    bool signal = aboveWeeklyMean && priorLow > Low(i - 12) && low > priorLow && close > priorHigh &&
        deficit < 0m && deficit + Flow(i) > 0m;
    if (signal)
    {
        setups++;
    }

    if (opened >= 0)
    {
        // A stop resting before this candle gets priority over a time exit at the close.
        if (low <= stop || i - opened == 42)
        {
            decimal exit = low <= stop ? Math.Min(bar.Open.Value, stop) : decimal.Round((close + low) / 2m, 2);
            CheckFill(i, "sell", exit, quantity);
            opened = -1;
            eligible = i + (low <= stop ? 6 : 7); // A close-time sale is observed on the next frame.
        }
        else if (stop > floor || close - entry >= entry - floor)
        {
            stop = Math.Max(stop, decimal.Round(close - 2m * atr, 2));
        }
    }
    else if (signal && i >= eligible)
    {
        floor = stop = priorLow;
        decimal size = Math.Min(cash * 0.003m / (high - floor), cash * 0.15m / high);
        quantity = decimal.Floor(size * 1_000_000m) / 1_000_000m;
        entry = decimal.Round((high + close) / 2m, 2);
        CheckFill(i, "buy", entry, quantity);
        opened = i;
    }
}

var summary = result["currencies"]!.AsArray().Single(c => c!["currency"]!.ToString() == "USDT")!;
if (bars.Count != 8766 || next != fills.Count || opened >= 0 ||
    summary["endingBalance"]!.GetValue<decimal>() != cash || summary["totalCommissions"]!.GetValue<decimal>() != fees)
{
    throw new InvalidDataException("Unexpected coverage, open position, fill count, fees or balance.");
}

if (!JsonNode.DeepEquals(ReadReport(Submitted), result))
{
    throw new InvalidDataException("Replay differs from the submitted report outside the three wall-clock fields.");
}

Console.WriteLine($"Matched {setups} setups, {next} fills, {fees} USDT fees and {cash} USDT ending cash. Reports agree.");

static JsonObject ReadReport(string path)
{
    var report = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
    report.Remove("runStarted");
    report.Remove("runFinished");
    report.Remove("elapsedSeconds");
    return report;
}
