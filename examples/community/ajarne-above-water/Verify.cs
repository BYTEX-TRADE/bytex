#:project ../../../src/Bytex.Backtest/Bytex.Backtest.csproj
#:project ./AboveWater.csproj
#:property PublishAot=false

// Independent ledger checks on fresh replays. Use -- stress or -- capacity for execution tests, -- neighbours for nearby settings.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Data;
using Ajarne;

const string Folder = "examples/community/ajarne-above-water";
const string Expected = "583e63613791131d6baeb9896d3f6af32d199d0dcb5247f521a47824c8d080ba";
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args is not ([] or ["stress"] or ["neighbours"] or ["capacity"] or ["grid"]))
{
    throw new ArgumentException("Use no arguments, 'stress', 'neighbours', 'capacity' or 'grid'.");
}

Require(AboveWater.NormalizeLeg([], 0.5m).Length == 0, "Empty side.");
Require(AboveWater.NormalizeLeg([0m, 0m], -0.5m).Length == 0, "Zero dispersion on one side.");
Require(AboveWater.NormalizeLeg([0m, 1m, 2m], -0.5m).SequenceEqual(new[] { 0m, -0.166667m, -0.333333m }),
    "Zero dispersion on one contract.");
Require(AboveWater.NormalizeLeg([1m, 3m], 0.5m).SequenceEqual(new[] { 0.125m, 0.375m }), "Ordinary allocation.");
Console.WriteLine("Passed 4 allocation checks.");

var config = Read("backtest.json");
var payload = JsonNode.Parse(File.ReadAllText($"{Folder}/backtest.json"))!["strategies"]![0]!["payload"]!;
var rule = BytexJson.Deserialize<AboveWaterConfig>(payload.ToJsonString())!;
Require(rule.Band == 0.05m && rule.AdverseMove == 0.02m && rule.AdverseBand == 0.0375m && rule.Leg == 1.25m, "Unexpected thresholds.");
Require(rule.Riders.Count == 2 && rule.Riders["BTC"] == 0.15625m && rule.Riders["ETH"] == 0.15625m && rule.DailyVolumeShare == 0.0075m && rule.ExitHour == 23,
    "Unexpected riders, volume cap or exit hour.");
foreach (int side in new[] { -1, 1 })
{
    decimal target = side * 0.03m;
    Require(AboveWater.RebalanceBand(rule, target, 100m, 100m - side * 1.99m) == rule.Band, "Inside threshold.");
    Require(AboveWater.RebalanceBand(rule, target, 100m, 100m - side * 2m) == rule.AdverseBand, "Threshold equality.");
    Require(AboveWater.RebalanceBand(rule, target, 0.01m, 0.01m - side * 0.0003m) == rule.AdverseBand, "Beyond threshold.");
    Require(AboveWater.RebalanceBand(rule, target, 100m, 100m + side * 4m) == rule.Band, "Favorable move.");
    Require(AboveWater.RebalanceBand(rule with { AdverseMove = 0m }, target, 100m, 100m - side * 5m) == rule.Band,
        "Override disabled.");
}

Console.WriteLine("Passed 10 rebalance threshold checks.");
if (args is ["grid"])
{
    var alternate = JsonNode.Parse(File.ReadAllText($"{Folder}/backtest.json"))!;
    alternate["strategies"]![0]!["payload"]!["trailingGrid"] = true;
    var gridConfig = BytexJson.Deserialize<BacktestRunConfig>(alternate.ToJsonString())! with { OutputDirectory = null };
    var grid = await Run("trailing price grid", gridConfig);
    ShowSensitivity(grid);
    return;
}

if (args is ["neighbours"])
{
    // Each replay changes the payload of backtest.json as shown. The last one is Above Water v4 itself: half the account per side,
    // the 2% and 1.5% bands, no riders, no volume cap, exits until 07:00 and v4's six settlements. It must end at v4's balance and
    // print v4's digest. "v4's size" keeps everything new and scales the book, the riders and the bands back to v4's half.
    var v4Settlements = new JsonObject
    {
        ["LEND"] = "2020-10-10T00:00:00Z", ["FTM"] = "2025-01-06T09:00:00Z", ["EOS"] = "2025-05-21T09:00:00Z",
        ["DEGO"] = "2026-04-21T09:00:00Z", ["DENT"] = "2026-04-21T09:00:00Z", ["TRU"] = "2026-04-21T09:00:00Z",
    };
    var cases = new (string Name, Action<JsonNode> Change, decimal Expected)[]
    {
        ("retention 0.02", p => p["retention"] = 0.02m, 2729655.82m),
        ("retention 0.03", p => p["retention"] = 0.03m, 2650233.84m),
        ("retention 0.035", p => p["retention"] = 0.035m, 3280577.39m),
        ("retention 0.045", p => p["retention"] = 0.045m, 3525007.19m),
        ("retention 0.05", p => p["retention"] = 0.05m, 3896715.68m),
        ("no riders", p => p["riders"] = new JsonObject(), 3511806.29m),
        ("no volume cap", p => p["dailyVolumeShare"] = 0m, 6267356.91m),
        ("v4's size", p =>
        {
            p["leg"] = 0.5m; p["band"] = 0.02m; p["adverseBand"] = 0.015m; p["riders"] = new JsonObject { ["BTC"] = 0.0625m, ["ETH"] = 0.0625m };
        }, 650425.66m),
        ("v4 settings", p =>
        {
            p["leg"] = 0.5m; p["band"] = 0.02m; p["adverseBand"] = 0.015m; p["riders"] = new JsonObject();
            p["dailyVolumeShare"] = 0m; p["exitHour"] = 7; p["settlements"] = v4Settlements.DeepClone();
        }, 510905.98m),
    };
    foreach (var (name, change, expected) in cases)
    {
        var control = JsonNode.Parse(File.ReadAllText($"{Folder}/backtest.json"))!;
        change(control["strategies"]![0]!["payload"]!);
        var variant = BytexJson.Deserialize<BacktestRunConfig>(control.ToJsonString())! with { OutputDirectory = null };
        var outcome = await Run(name, variant);
        ShowSensitivity(outcome);
        Require(Math.Abs(outcome.Currencies.Single().EndingBalance - expected) < 0.01m, $"{name} result changed.");
    }

    Console.WriteLine($"All {cases.Length} neighbouring runs reproduced.");
    return;
}

if (args is ["stress"])
{
    const decimal Rate = 0.002m;
    var fees = new FeeSettings { Mode = FeeSettings.CustomMode, Maker = Rate, Taker = Rate, Note = "double trading costs" };
    var higher = await Run("double fees", config with { Venues = [config.Venues.Single() with { Fees = fees }] });
    ShowSensitivity(higher);
    Require(Math.Abs(higher.Currencies.Single().EndingBalance - 4467717.61m) < 0.01m, "Double-fee result changed.");
    var slower = new FeeSettings { Mode = FeeSettings.CustomMode, Maker = 0.0015m, Taker = 0.0015m, Note = "1.5x trading costs" };
    var both = await Run("1.5x fees and 1% of hourly volume",
        config with { Venues = [config.Venues.Single() with { Fees = slower, BarVolumeShare = 0.01m }] });
    ShowSensitivity(both);
    Require(Math.Abs(both.Currencies.Single().EndingBalance - 4135502.86m) < 0.01m, "Combined stress result changed.");
    return;
}

if (args is ["capacity"])
{
    foreach ((decimal share, decimal expected) in new[] { (0.01m, 4703445.77m), (0.001m, 2235225.39m) })
    {
        var venue = config.Venues.Single() with { BarVolumeShare = share };
        var variant = config with { Venues = [venue] };
        var reduced = await Run($"hourly cap {share:P1}", variant);
        await CheckLimits(reduced, variant, expectedOvernightDays: share == 0.01m ? 5 : 19);
        Require(Math.Abs(reduced.Currencies.Single().EndingBalance - expected) < 0.01m, "Capacity result changed.");
    }

    Console.WriteLine("Both volume limits reproduced.");
    return;
}

var published = await Run("published", config);
string replay = Digest(ReportWriter.ToJson(published, indented: false));
string saved = Digest(File.ReadAllText($"{Folder}/result.json"));
Console.WriteLine($"full replay SHA-256 {replay}");
Require(saved == replay, $"result.json differs from the replay ({saved}).");
Require(replay == Expected, "Unexpected reference digest.");
// The signal clock and the execution clock must stay separate. Check every market against
// its own hourly data. Funding must reflect the position actually carried at settlement.
var rates = new MarketArchive("data/ajarne-above-water");
int checkedPayments = 0, sameHour = 0;
var fills = published.Fills.ToLookup(f => f.MarketKey);
var funding = published.Funding.ToLookup(f => f.MarketKey);
foreach (var stream in config.Data.Where(s => s.CatalogPath == "data/ajarne-above-water-hours"))
{
    var series = stream.CandleSeries!.Value;
    var key = series.MarketKey;
    if (!fills.Contains(key))
    {
        continue;
    }

    var trades = fills[key].OrderBy(f => f.EventTime).ToArray();
    int index = 0;
    decimal held = 0m;
    var booked = funding[key].ToDictionary(p => p.Timestamp);
    foreach (var rate in (await rates.FundingRatesAsync(key)).OrderBy(r => r.EventTime))
    {
        // Hourly feeds precede funding at the same timestamp.
        while (index < trades.Length && trades[index].EventTime <= rate.EventTime)
        {
            var trade = trades[index++];
            held += trade.LastQty.Value * (trade.Side == OrderSide.Buy ? 1m : -1m);
        }

        if (held == 0m || rate.Rate == 0m)
        {
            Require(!booked.ContainsKey(rate.EventTime), $"Funding on flat inventory or a zero rate on {key}.");
            continue;
        }

        Require(booked.ContainsKey(rate.EventTime), $"Missing payment for {key} at {rate.EventTime}.");
        var payment = booked[rate.EventTime];
        checkedPayments++;
        if (index > 0 && trades[index - 1].EventTime == rate.EventTime)
        {
            sameHour++;
        }
        Require(payment.Rate == rate.Rate, $"Settlement rate differs on {key} at {rate.EventTime}.");
        Require(Math.Abs(payment.Amount + held * payment.Price * payment.Rate) <= 0.00000001m,
            $"Funding amount differs for {key} at {payment.Timestamp}.");
        Require(held == payment.Quantity, $"Funding quantity differs for {key} at {payment.Timestamp}.");
    }
}

Require(checkedPayments == published.Funding.Count, "Unmatched funding payments.");
Console.WriteLine($"Verified {checkedPayments:N0} funding rates, quantities and amounts ({sameHour} coincident fills), net {published.Funding.Sum(f => f.Amount):N2} USDT.");

await CheckLimits(published, config, expectedOvernightDays: 0);
Console.WriteLine("All checks passed.");

static BacktestRunConfig Read(string path) =>
    BytexJson.Deserialize<BacktestRunConfig>(File.ReadAllText($"{Folder}/{path}"))! with { OutputDirectory = null };

static AboveWaterConfig Rule(BacktestRunConfig run) => BytexJson.Deserialize<AboveWaterConfig>(run.Strategies.Single().Payload.GetRawText())!;

// Regression checks on archived marks. Orders can remain unfilled when liquidity is scarce.
// The 1% test samples hourly closes. It cannot guarantee a continuous limit.
static async Task CheckLimits(BacktestResult result, BacktestRunConfig run, int expectedOvernightDays)
{
    const decimal Limit = 0.01m;
    AboveWaterConfig rule = Rule(run);
    var days = new MarketArchive("data/ajarne-above-water");
    var hours = new MarketArchive("data/ajarne-above-water-hours");
    UnixNanos first = UnixNanos.Parse(rule.Lists.Keys.Order(StringComparer.Ordinal).First() + "-01T00:00:00Z");

    List<UnixNanos> closed = [];
    List<Bar> trend = [];
    foreach (Bar day in (await days.BarsAsync(rule.Bitcoin)).OrderBy(b => b.EventTime))
    {
        trend.Add(day);
        if (day.EventTime >= first && day.EventTime < run.End &&
            (trend.Count < rule.TrendDays || day.Close.Value <= trend.TakeLast(rule.TrendDays).Average(b => b.Close.Value)))
        {
            closed.Add(day.EventTime);
        }
    }

    decimal largest = 0m, largestHigh = 0m, earlyPeak = 0m;
    HashSet<UnixNanos> early = [];
    string highLocation = "";
    string where = "";
    HashSet<UnixNanos> late = [], left = [];
    var fills = result.Fills.ToLookup(f => f.MarketKey);
    foreach (CandleSeries series in rule.Candles.Where(c => fills.Contains(c.MarketKey)))
    {
        // What the coin traded in a day, on average over its last 30 daily candles, by the midnight that closes them.
        Dictionary<UnixNanos, decimal> traded = [];
        List<Bar> recent = [];
        foreach (Bar day in (await days.BarsAsync(series)).OrderBy(b => b.EventTime))
        {
            if (recent.Count > 0 && day.EventTime.Value - recent[^1].EventTime.Value > UnixNanos.NanosPerDay)
            {
                recent.Clear(); // the strategy forgets the history of a contract that comes back
            }

            recent.Add(day);
            traded[day.EventTime] = recent.TakeLast(30).Average(b => b.Volume.Value * b.Close.Value);
        }

        var trades = fills[series.MarketKey].OrderBy(f => f.EventTime).ToArray();
        decimal Held(UnixNanos time) => trades.TakeWhile(f => f.EventTime <= time).Sum(f => f.LastQty.Value * (f.Side == OrderSide.Buy ? 1m : -1m));
        foreach (UnixNanos midnight in closed)
        {
            if (Held(midnight.AddNanos(7 * UnixNanos.NanosPerHour)) != 0m)
            {
                late.Add(midnight);
            }

            if (Held(midnight.AddNanos(UnixNanos.NanosPerDay)) != 0m)
            {
                left.Add(midnight);
            }
        }

        int next = 0;
        decimal held = 0m;
        CandleSeries hourly = CandleSeries.Parse(series.ToString().Replace("/day/1/", "/hour/1/", StringComparison.Ordinal));
        foreach (Bar hour in (await hours.BarsAsync(hourly)).OrderBy(b => b.EventTime))
        {
            int before = next;
            while (next < trades.Length && trades[next].EventTime <= hour.EventTime)
            {
                held += trades[next].LastQty.Value * (trades[next].Side == OrderSide.Buy ? 1m : -1m);
                next++;
            }

            UnixNanos midnight = new UnixNanos(hour.EventTime.Value - 1).FloorTo(UnixNanos.NanosPerDay);
            if (held == 0m || !traded.TryGetValue(midnight, out decimal daily) || daily <= 0m)
            {
                continue;
            }

            long elapsed = hour.EventTime.Value - midnight.Value;
            decimal share = Math.Abs(held) * hour.Close.Value / daily;
            if (elapsed == UnixNanos.NanosPerHour && share > Limit)
            {
                early.Add(midnight);
                earlyPeak = Math.Max(earlyPeak, share);
            }

            if (elapsed >= 7 * UnixNanos.NanosPerHour && share > largest)
            {
                (largest, where) = (share, $"{series.MarketKey.Symbol} at {hour.EventTime.ToDateTimeOffset():yyyy-MM-dd HH:mm}");
            }

            // Only use a high when the entire hour follows 07:00 and inventory did not change.
            if (elapsed > 7 * UnixNanos.NanosPerHour && before == next && Math.Abs(held) * hour.High.Value / daily > largestHigh)
            {
                largestHigh = Math.Abs(held) * hour.High.Value / daily;
                highLocation = $"{series.MarketKey.Symbol}, hour ending {hour.EventTime.ToDateTimeOffset():yyyy-MM-dd HH:mm}";
            }
        }
    }

    Console.WriteLine($"At 01:00 UTC: {early.Count} days above 1%, maximum excess-day share {earlyPeak:P4}.");
    Console.WriteLine($"Largest holding at available hourly closes from 07:00 through midnight UTC: {largest:P4} ({where}).");
    Console.WriteLine($"Largest share at a bar high after 07:00 UTC with unchanged inventory: {largestHigh:P4} ({highLocation}).");
    Console.WriteLine($"Bitcoin gate closed on {closed.Count:N0} days: {late.Count} still held something at 07:00 UTC, {left.Count} at midnight.");
    Require(largest > 0m && largest <= Limit, "Hourly closing exposure outside the expected range.");
    Require(closed.Count == 1017 && left.Count == expectedOvernightDays, "Unexpected number of cash signals or overnight holdings.");
}

static void ShowSensitivity(BacktestResult result)
{
    Console.WriteLine($"Control report SHA-256 {Digest(ReportWriter.ToJson(result, indented: false))}");
}

static async Task<BacktestResult> Run(string name, BacktestRunConfig run)
{
    PluginRegistry registry = new();
    registry.AddPlugin(new AboveWaterPlugin());
    BacktestResult result = (await new BacktestNode(registry).RunAsync([run])).Single();
    int exitHour = Rule(run).ExitHour;
    Require(result.FaultedStrategies.Count == 0 && result.Liquidations.Count == 0, "Fault or liquidation.");
    Require(result.Orders.Count > 0, "No orders.");
    var canceled = result.Orders.Where(o => o.Status == OrderStatus.Canceled)
        .ToDictionary(o => (o.MarketKey, o.Side, o.TsLast), o => o.Quantity.Value - o.FilledQuantity.Value);
    int replacements = 0;
    foreach (var order in result.Orders)
    {
        long offset = order.CreatedTime.Value % UnixNanos.NanosPerDay;
        Require(order.TsLast == order.CreatedTime.AddNanos(UnixNanos.NanosPerHour), "Unexpected order duration.");
        Require(order.FilledQuantity.Value <= order.Quantity.Value &&
            (order.FilledQuantity.Value == order.Quantity.Value) == (order.Status == OrderStatus.Filled), "Unexpected fill total.");
        Require(order.Type == OrderType.Limit && offset >= UnixNanos.NanosPerHour &&
            offset < exitHour * UnixNanos.NanosPerHour && offset % UnixNanos.NanosPerHour == 0 &&
            order.Status is OrderStatus.Filled or OrderStatus.Canceled, "Invalid limit order.");
        if (offset > UnixNanos.NanosPerHour)
        {
            Require(canceled.Remove((order.MarketKey, order.Side, order.CreatedTime), out decimal left) &&
                left == order.Quantity.Value, "Refreshed limit does not match the canceled amount.");
            replacements++;
        }
    }

    // An adjustment is given up at 03:00, an exit or a cut back to the volume cap at the exit hour.
    Require(canceled.Keys.All(k => (k.TsLast.Value % UnixNanos.NanosPerDay) / UnixNanos.NanosPerHour is var hour && (hour == 3 || hour == exitHour)),
        "Early cancellation.");
    Require(result.Positions.All(p => p.TsClosed is not null), "Unclosed position.");
    var stats = result.Currencies.Single(c => c.Currency.Code == "USDT");
    decimal cash = 100_000m;
    var orders = result.Orders.ToDictionary(o => o.ClientOrderId);
    var quantities = result.Fills.ToLookup(f => f.ClientOrderId);
    foreach (var order in result.Orders)
    {
        var group = quantities[order.ClientOrderId];
        Require(group.Sum(f => f.LastQty.Value) == order.FilledQuantity.Value, $"Quantity mismatch on {order.ClientOrderId}.");
        foreach (var f in group)
        {
            Require(f.Side == order.Side && f.MarketKey == order.MarketKey && f.EventTime == order.TsLast,
                $"Invalid fill on {order.ClientOrderId}.");
            decimal direction = f.Side == OrderSide.Buy ? -1m : 1m;
            cash += direction * f.LastQty.Value * f.LastPx.Value - f.Commission.Amount;
        }
    }

    var archive = new MarketArchive("data/ajarne-above-water-hours");
    var streams = run.Data.Where(s => s.CatalogPath == "data/ajarne-above-water-hours")
        .Select(s => s.CandleSeries!.Value).ToDictionary(s => s.MarketKey);
    decimal cap = run.Venues.Single().BarVolumeShare ?? throw new InvalidDataException("A bar volume cap is required.");
    var byMarket = result.Fills.ToLookup(f => f.MarketKey);
    foreach (var group in result.Orders.GroupBy(o => o.MarketKey))
    {
        var marketFills = byMarket[group.Key];
        Require(marketFills.Sum(f => f.LastQty.Value * (f.Side == OrderSide.Buy ? 1m : -1m)) == 0m, $"Inventory in {group.Key}.");
        var hours = (await archive.BarsAsync(streams[group.Key])).ToDictionary(b => b.EventTime);
        foreach (var order in group)
        {
            var reference = hours[order.CreatedTime];
            Require(order.Price is { } price && (order.Side == OrderSide.Buy ? price < reference.Close : price > reference.Close),
                $"Non-passive price on {group.Key}.");
        }

        foreach (var interval in marketFills.GroupBy(f => f.EventTime))
        {
            Bar bar = hours[interval.Key];
            Require(interval.Sum(f => f.LastQty.Value) <= bar.Volume.Value * cap, $"Volume cap exceeded on {group.Key}.");
            foreach (var f in interval)
            {
                var order = orders[f.ClientOrderId];
                Require(f.LiquiditySide == LiquiditySide.Maker && f.LastPx == order.Price &&
                    (f.Side == OrderSide.Buy ? bar.Low < f.LastPx : bar.High > f.LastPx), $"Uncrossed limit on {group.Key}.");
            }
        }
    }

    int makers = result.Fills.Count(f => f.LiquiditySide == LiquiditySide.Maker);
    Console.WriteLine($"Verified next-hour timing, prices and volume. {makers:N0} maker fills, {replacements} replacements, {canceled.Count} final cancellations.");

    cash += result.Funding.Sum(f => f.Amount);
    Require(Math.Abs(cash - stats.EndingBalance) < 0.01m, $"Final balance {stats.EndingBalance} differs from ledger {cash}.");
    decimal peak = stats.StartingBalance, drawdown = 0m;
    foreach (var p in result.EquityCurves[stats.Currency])
    {
        peak = Math.Max(peak, p.Equity);
        drawdown = Math.Max(drawdown, 1m - p.Equity / peak);
    }

    Console.WriteLine($"{name}: {result.Orders.Count:N0} orders, {result.Fills.Count:N0} fills, {cash:N2} USDT from the ledger, {stats.EndingBalance:N2} reported, {drawdown:P2} peak-to-trough.");
    return result;
}

// Keep every row. Only three run timings vary by machine. Round the two floating-point ratios
// to ten decimal places to tolerate small CPU differences. No files are modified.
static string Digest(string json)
{
    JsonObject root = JsonNode.Parse(json)!.AsObject();
    root.Remove("runStarted");
    root.Remove("runFinished");
    root.Remove("elapsedSeconds");
    foreach (JsonNode? item in root["currencies"]!.AsArray())
    {
        foreach (string key in new[] { "sharpeRatio", "sortinoRatio" })
        {
            if (item![key] is { } ratio)
            {
                item[key] = Math.Round(ratio.GetValue<double>(), 10);
            }
        }
    }

    return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToJsonString())));
}

static void Require(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidDataException(message);
    }
}
