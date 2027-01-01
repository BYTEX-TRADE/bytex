using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VolumeReclaim;

internal static class Checks
{
    private static void Require(bool ok, string message)
    {
        if (!ok)
        {
            throw new InvalidDataException(message);
        }
    }

    private static decimal Read(JsonNode fill, string name) =>
        decimal.Parse(fill[name]!.GetValue<string>().Split(' ')[0], CultureInfo.InvariantCulture);

    internal static void Run()
    {
        var auction = new Auction();
        foreach (var (i, r) in Fixture("touch").Values.Take(336).Index())
        {
            if (i < 335)
            {
                Require(auction.Observe() is null, "Traded during warmup");
            }

            auction.Add(new(r[0], r[3], r[4]));
        }

        var v = auction.Observe()!.Value;
        Require(v.Qualified && v.Low == 97 && v.Price == 110 && v.Fast == 3026m / 28m, "Window boundaries");
        Require(!(v with { Price = v.Fast }).Qualified && !(v with { Middle = v.Slow }).Qualified &&
            !(v with { Fast = v.Middle }).Qualified, "Accepting ties");
        auction.Add(new(101, 102, 4000));
        Require(auction.Observe()!.Value.Fast == (3026m - 108m + 204m) / 29m, "Volume weighting");
        Require(Auction.Ratchet(65, 62) == 65 && Auction.Ratchet(65, 70) == 70, "Stop loosened");
        Require(Auction.Size(110, 97) == new Ticket(0.75717422m, 97, 110), "Unexpected base size");
        Require(Auction.Size(100, 0) is null && Auction.Size(100, 101) is null &&
            Auction.Size(100, 100) is null && Auction.Size(50_000_000, 10) is null, "Invalid size");

        foreach (var p in new[] { 20m, 500m, 50_000m, 100_000m })
        {
            decimal previous = decimal.MaxValue;
            for (int basisPoints = 1; basisPoints <= 5000; basisPoints++)
            {
                decimal s = p * (1m - basisPoints / 10_000m);
                decimal q = Auction.Size(p, s)!.Value.Quantity;
                Require(q > 0 && q <= previous && q * p <= 300m &&
                    q * (p - s + 0.001m * (p + s)) <= 10m &&
                    q * (p - s + 0.03m * p + 0.002m * (p + s)) <= 15m,
                    "Risk or monotonicity check failed");
                previous = q;
            }
        }

        foreach (int minutes in new[] { 360, 60, 15 })
        {
            var bucket = new Bucket(minutes);
            int width = 360 / minutes;
            for (int i = 0; i < width * 2; i++)
            {
                var sample = bucket.Add(new(10 + i, 20 + i, 2));
                Require((i + 1) % width == 0
                    ? sample == new Candle(10 + i + 1 - width, 20 + i, width * 2)
                    : sample is null, "Wrong six-hour aggregation");
            }
        }

        Console.WriteLine("Passed warmup, signal, stop, three resolutions and 20,000 sizing cases.");
        var saved = Executions();
        Require(saved.Length == 85 && saved.Select(t => (t.Run, t.BuyUtcSeconds)).Distinct().Count() == saved.Length,
            "Expected one row per executed entry");
        foreach (var group in saved.GroupBy(t => t.Run))
        {
            var (count, net, best) = group.Key switch
            {
                "volume-reclaim" => (23, 106.40m, 69.42m),
                "hourly" => (7, 271.67m, 172.31m),
                "quarter" => (7, 130.16m, 70.30m),
                "hourly-recent" => (24, 106.82m, 70.94m),
                "quarter-recent" => (24, 49.72m, 49.39m),
                _ => throw new InvalidDataException("Unexpected run " + group.Key),
            };
            Require(group.Count() == count, "Incomplete run " + group.Key);
            CostTest(group.ToArray(), net, best);
        }
        PairedExclusions(saved, "");
        PairedExclusions(saved, "-recent");
    }

    // Short, fully specified execution scenarios. No borrowed market history.
    internal static readonly string[] Examples =
        ["touch", "miss", "gap", "thin", "through", "ratchet", "terminal", "thin-exit"];

    internal static SortedDictionary<long, decimal[]> Fixture(string id)
    {
        var rows = new SortedDictionary<long, decimal[]>();
        for (int i = 0; i < 344; i++)
        {
            decimal close = i switch { < 224 => 90m, < 308 => 100m, < 335 => 108m, 335 => 110m, _ => 109m };
            decimal low = i switch { < 224 => 88m, 280 => 97m, < 308 => 99m, _ => 104m };
            decimal open = close;
            decimal volume = 2000m;
            if (i == 336)
            {
                open = 110m;
                if (id == "miss")
                {
                    close = 111m;
                }
                if (id == "through")
                {
                    low = close = 95m;
                }
                if (id == "thin")
                {
                    volume = 1m;
                }
            }

            if (i == 337 && id is not ("terminal" or "ratchet"))
            {
                low = 96m;
                if (id == "gap")
                {
                    (open, low, close) = (82m, 79m, 80m);
                }
                if (id == "thin-exit")
                {
                    volume = 1m;
                }
            }

            if (id == "ratchet" && i == 340)
            {
                low = 98m;
            }

            rows.Add(1_577_836_800L + 21_600L * i, [low, Math.Max(open, close) + 1m, open, close, volume]);
        }

        return rows;
    }

    internal static void ExamplesMatch(string directory)
    {
        foreach (string id in Examples)
        {
            var data = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, id, "result.json")))!;
            var orders = data["orders"]!.AsArray();
            var fills = data["fills"]!.AsArray();
            var entry = orders[0]!;
            Require(data["runId"]!.GetValue<string>() == id && data["iterations"]!.GetValue<int>() == 344 &&
                data["faultedStrategies"]!.AsArray().Count == 0 && data["trades"]!["openPositions"]!.GetValue<int>() == 0 &&
                entry["timeInForce"]!.GetValue<string>() == "atTheClose" && Read(entry, "price") == 110m &&
                Read(entry, "quantity") == 0.75717422m && orders.Count(o => o!["side"]!.GetValue<string>() == "buy") == 1,
                id + " setup or flatness");
            if (id == "miss")
            {
                Require(fills.Count == 0 && orders.Count == 1 &&
                    entry["status"]!.GetValue<string>() == "expired", "Limit chased a higher close");
                continue;
            }

            decimal actual = Read(entry, "filledQuantity");
            Require(actual == (id == "thin" ? 0.001m : 0.75717422m) &&
                Read(fills[0]!, "lastPx") == (id == "through" ? 95 : 109) &&
                fills.Skip(1).All(f => f!["side"]!.GetValue<string>() == "sell") &&
                fills.Skip(1).Sum(f => Read(f!, "lastQty")) == actual, id + " unmatched quantity");

            var exit = orders[1]!;
            Require(Read(exit, "quantity") == actual &&
                exit["createdTime"]!.GetValue<long>() == fills[0]!["eventTime"]!.GetValue<long>(),
                id + " wrong protective quantity or time");
            if (id == "through")
            {
                Require(exit["type"]!.GetValue<string>() == "market" && Read(fills[1]!, "lastPx") == 95,
                    "Did not flatten an entry below its stop");
                continue;
            }

            Require(exit["type"]!.GetValue<string>() == "stopMarket" &&
                Read(exit, "triggerPrice") == (id is "ratchet" or "terminal" ? 99 : 97), id + " stop");
            if (id == "terminal")
            {
                Require(exit["status"]!.GetValue<string>() == "canceled" &&
                    orders[2]!["type"]!.GetValue<string>() == "market", "End close");
                continue;
            }

            Require(Read(fills[1]!, "lastPx") == (id == "gap" ? 82 : id == "ratchet" ? 99 : 97) &&
                fills.Count == (id == "thin-exit" ? 3 : 2), id + " stop fill");
        }

        Console.WriteLine("Eight engine fixtures passed, including gap and partial fills on both sides.");
    }

    // Check the five BTC replays together. A partially filled buy can be "expired".
    // Match the sell to the inventory, without relying on a status-string count.
    // Each of these five BTC runs has one buy fill and one sell fill per position.
    // Quantities reflect partial purchases. The adverse engine fixtures can have multiple exits.
    private sealed record Execution(string Run, long BuyUtcSeconds, decimal Quantity, decimal Buy, decimal Sell,
        decimal BuyFee, decimal SellFee)
    {
        internal decimal Net => decimal.Round(Quantity * (Sell - Buy), 2, MidpointRounding.ToEven) - BuyFee - SellFee;
        internal decimal Turnover => Quantity * (Buy + Sell);
    }

    private static Execution[] Executions() =>
        JsonSerializer.Deserialize<Execution[]>(File.ReadAllText(Path.Combine(Program.Entry, "executions.json")))!;

    private static void CostTest(Execution[] trades, decimal net, decimal best)
    {
        Require(trades.Length > 1 && trades.All(t => t.Quantity > 0 && t.Buy > 0 && t.Sell > 0 &&
            t.BuyFee >= 0 && t.SellFee >= 0) && trades.Sum(t => t.Net) == net, "USD trade reconciliation");
        var winner = trades.MaxBy(t => t.Net)!;
        Require(winner.Net == best && best > 0, "Largest winner mismatch");
        decimal total = trades.Sum(t => t.Turnover);
        // Drop both sides of that same trade, including fees, before charging any incremental costs.
        decimal retained = total - winner.Turnover;
        decimal left = net - best;
        decimal perBp = retained / 10_000m;
        Console.WriteLine($"{winner.Run} net {net:F2} USD. Extra break-even cost {net * 10_000m / total:F2} bp per side.");
        Console.WriteLine($"  Without the best trade, {left:F2} USD on {retained:F2} USD turnover, {left / perBp:F2} bp to break even. " +
            $"An extra 1 bp leaves {left - perBp:F2} USD and 10 bp leaves {left - 10m * perBp:F2} USD.");
    }

    private static void PairedExclusions(Execution[] trades, string suffix)
    {
        var hour = trades.Where(t => t.Run == "hourly" + suffix).ToDictionary(t => t.BuyUtcSeconds);
        var quarter = trades.Where(t => t.Run == "quarter" + suffix).ToDictionary(t => t.BuyUtcSeconds);
        Require(hour.Keys.ToHashSet().SetEquals(quarter.Keys), "Different hourly and 15-minute entries");
        var dates = new[] { hour.Values.MaxBy(t => t.Net)!.BuyUtcSeconds,
            quarter.Values.MaxBy(t => t.Net)!.BuyUtcSeconds }.Distinct().ToArray();

        void Exclude(long[] removed)
        {
            var kept = hour.Keys.Except(removed).ToArray();
            var labels = removed.Select(t => DateTimeOffset.FromUnixTimeSeconds(t).ToString("yyyy-MM-dd"));
            Console.WriteLine($"Exclude {string.Join(" and ", labels)} UTC from both. " +
                $"Hourly {kept.Sum(t => hour[t].Net):F2} USD, 15m {kept.Sum(t => quarter[t].Net):F2} USD.");
        }

        foreach (long date in dates)
        {
            Exclude([date]);
        }

        if (dates.Length > 1)
        {
            Exclude(dates);
        }
    }

    internal static void CompareBars(string root)
    {
        var saved = Executions();
        var reproduced = new List<Execution>();
        long[] Times(string id, int minutes, int attempts, int filled, int partial)
        {
            var report = JsonNode.Parse(File.ReadAllText(Path.Combine(root, id, "result.json")))!;
            var orders = report["orders"]!.AsArray();
            var fills = report["fills"]!.AsArray();
            var buys = orders.Where(o => o!["side"]!.GetValue<string>() == "buy").ToList();
            const long day = 86_400_000_000_000L;
            Require(report["runId"]!.GetValue<string>() == id && report["faultedStrategies"]!.AsArray().Count == 0 &&
                report["trades"]!["openPositions"]!.GetValue<int>() == 0 && fills.Count == 2 * filled &&
                buys.Count == attempts && buys.All(o => o!["timeInForce"]!.GetValue<string>() == "atTheClose" &&
                    o["tsLast"]!.GetValue<long>() % day == day / 4 &&
                    o["tsLast"]!.GetValue<long>() - o["createdTime"]!.GetValue<long>() == minutes * 60_000_000_000L &&
                    Read(o, "quantity") * Read(o, "price") <= 300m), id + " order timing, count or cap");
            var executed = buys.Where(b => Read(b!, "filledQuantity") > 0).ToArray();
            Require(executed.Length == filled &&
                executed.Count(b => Read(b!, "filledQuantity") < Read(b!, "quantity")) == partial, id + " partial fills");

            var stressed = new List<decimal>();
            var timestamps = new List<long>();
            for (int i = 0; i < filled; i++)
            {
                var buy = fills[2 * i]!;
                var sell = fills[2 * i + 1]!;
                var order = executed.Single(o => o!["clientOrderId"]!.GetValue<string>() == buy["clientOrderId"]!.GetValue<string>())!;
                long at = buy["eventTime"]!.GetValue<long>();
                var guard = orders.Single(o => o!["type"]!.GetValue<string>() == "stopMarket" &&
                    o["createdTime"]!.GetValue<long>() == at)!;
                decimal q = Read(order, "filledQuantity");
                decimal p = Read(order, "price");
                Require(q == Read(guard, "quantity") && q == Read(buy, "lastQty") && q == Read(sell, "lastQty") &&
                    Read(buy, "lastPx") <= p && sell["side"]!.GetValue<string>() == "sell" &&
                    at == order["tsLast"]!.GetValue<long>(), id + " timing, price or protection");
                stressed.Add(q * (Read(sell, "lastPx") * 0.995m * 0.998m - p * 1.002m));
                Require(buy["side"]!.GetValue<string>() == "buy" && at % 1_000_000_000L == 0 &&
                    sell["eventTime"]!.GetValue<long>() >= at, id + " fill order");
                reproduced.Add(new(id, at / 1_000_000_000L, q, Read(buy, "lastPx"), Read(sell, "lastPx"),
                    Read(buy, "commission"), Read(sell, "commission")));
                timestamps.Add(at);
            }

            var usd = report["currencies"]!.AsArray().Single(c => c!["currency"]!.GetValue<string>() == "USD")!;
            decimal net = usd["totalPnl"]!.GetValue<decimal>();
            decimal best = report["trades"]!["largestWinner"]!.GetValue<decimal>();
            CostTest(reproduced.TakeLast(filled).ToArray(), net, best);
            Console.WriteLine($"{id} net {net:F2}, without best {net - best:F2}, stressed {stressed.Sum():F2}, " +
                $"stressed without best {stressed.Sum() - stressed.Max():F2}");
            return timestamps.ToArray();
        }

        Times("volume-reclaim", 360, 50, 23, 0);
        Require(Times("hourly", 60, 19, 7, 0).SequenceEqual(Times("quarter", 15, 19, 7, 2)), "Earlier entry times");
        Require(Times("hourly-recent", 60, 52, 24, 0).SequenceEqual(Times("quarter-recent", 15, 52, 24, 3)), "Recent entry times");
        Require(saved.SequenceEqual(reproduced), "Saved executions differ from the engine results");
        Console.WriteLine($"Matched {saved.Length} recorded round trips against five engine runs.");
    }

    internal static void Compare(string path)
    {
        static JsonObject Stable(string file)
        {
            var result = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            foreach (string field in new[] { "runStarted", "runFinished", "elapsedSeconds" })
            {
                result.Remove(field);
            }

            return result;
        }

        var expected = Stable(Path.Combine(Program.Entry, "result.json"));
        var replay = Stable(path);
        if (!JsonNode.DeepEquals(expected, replay))
        {
            string fields = string.Join(", ", expected.Where(p => !JsonNode.DeepEquals(p.Value, replay[p.Key])).Select(p => p.Key));
            throw new InvalidDataException("Result changed. Inspect " + fields);
        }

        // Rebuild both USD totals with decimal arithmetic, independent of the report's aggregates.
        var fills = replay["fills"]!.AsArray();
        var orders = replay["orders"]!.AsArray();
        var buys = orders.Where(o => o!["side"]!.GetValue<string>() == "buy").ToArray();
        const long day = 86_400_000_000_000L;
        Require(buys.Length == 50 && buys.Count(b => b!["status"]!.GetValue<string>() == "expired") == 27 &&
            buys.All(o => o!["type"]!.GetValue<string>() == "limit" && o["timeInForce"]!.GetValue<string>() == "atTheClose" &&
                o["createdTime"]!.GetValue<long>() % day == 0 &&
                o["tsLast"]!.GetValue<long>() - o["createdTime"]!.GetValue<long>() == day / 4 &&
                Read(o, "quantity") * Read(o, "price") <= 300m), "Entry timing or cap");
        decimal atLimit = 0m, adverse = 0m;
        decimal gross = 0m, fees = 0m, rounded = 0m;
        for (int i = 0; i < fills.Count; i += 2)
        {
            var buy = fills[i]!;
            var sell = fills[i + 1]!;
            decimal quantity = Read(buy, "lastQty");
            if (buy["side"]!.GetValue<string>() != "buy" || sell["side"]!.GetValue<string>() != "sell" ||
                quantity != Read(sell, "lastQty"))
            {
                throw new InvalidDataException("Unexpected fill sequence.");
            }

            var entry = buys.Single(o => o!["clientOrderId"]!.GetValue<string>() ==
                buy["clientOrderId"]!.GetValue<string>())!;
            var exit = orders.Single(o => o!["clientOrderId"]!.GetValue<string>() ==
                sell["clientOrderId"]!.GetValue<string>())!;
            decimal cap = Read(entry, "price");
            Require(Read(buy, "lastPx") <= cap && Read(exit, "quantity") == quantity &&
                exit["type"]!.GetValue<string>() == "stopMarket" &&
                exit["createdTime"]!.GetValue<long>() == buy["eventTime"]!.GetValue<long>(), "Protection or price cap");

            // Reprice these same fills at the planned ceiling. No refitting or rerouting.
            decimal sale = Read(sell, "lastPx");
            atLimit += quantity * (sale * 0.999m - cap * 1.001m);
            adverse += quantity * (sale * 0.995m * 0.998m - cap * 1.002m);
            decimal move = quantity * (Read(sell, "lastPx") - Read(buy, "lastPx"));
            gross += move;
            rounded += decimal.Round(move, 2, MidpointRounding.ToEven);
            fees += Read(buy, "commission") + Read(sell, "commission");
        }

        var usd = replay["currencies"]!.AsArray().Single(c => c!["currency"]!.GetValue<string>() == "USD")!;
        if (fills.Count != 46 || fees != usd["totalCommissions"]!.GetValue<decimal>() ||
            rounded - fees != usd["totalPnl"]!.GetValue<decimal>() ||
            decimal.Round(10_000m + gross - fees, 2, MidpointRounding.ToEven) != usd["endingBalance"]!.GetValue<decimal>())
        {
            throw new InvalidDataException("USD fill reconciliation failed.");
        }

        Console.WriteLine("Matched the recorded run including orders, fills, balances and equity curves.");
        Console.WriteLine(FormattableString.Invariant($"Gross {gross} USD, fees {fees}, trade P&L {rounded - fees}."));
        Console.WriteLine(FormattableString.Invariant($"Ceiling fills {atLimit:F2} USD. With double fees and 0.5% worse exits {adverse:F2} USD."));
    }
}
