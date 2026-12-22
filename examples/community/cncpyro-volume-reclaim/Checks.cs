using System.Globalization;
using System.Text.Json.Nodes;

namespace VolumeReclaim;

// Dependency-free checks. No network, price history, wall clock or venue required.
internal static class Checks
{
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
        static decimal Read(JsonNode fill, string name) =>
            decimal.Parse(fill[name]!.GetValue<string>().Split(' ')[0], CultureInfo.InvariantCulture);
        var buys = replay["orders"]!.AsArray().Where(o => o!["side"]!.GetValue<string>() == "buy").ToArray();
        int canceled = 0;
        foreach (var order in buys)
        {
            decimal limit = Read(order!, "price");
            string status = order!["status"]!.GetValue<string>();
            bool validFill = status == "filled" && order["avgPx"]!.GetValue<decimal>() <= limit;
            bool skipped = status == "canceled" && Read(order, "filledQuantity") == 0m;
            if (order["type"]!.GetValue<string>() != "limit" || order["timeInForce"]!.GetValue<string>() != "ioc" ||
                limit * Read(order, "quantity") > 300m || !(validFill || skipped))
            {
                throw new InvalidDataException("Unexpected order, price, size or completion.");
            }

            canceled += skipped ? 1 : 0;
        }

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

            decimal move = quantity * (Read(sell, "lastPx") - Read(buy, "lastPx"));
            gross += move;
            rounded += decimal.Round(move, 2, MidpointRounding.ToEven);
            fees += Read(buy, "commission") + Read(sell, "commission");
        }

        var usd = replay["currencies"]!.AsArray().Single(c => c!["currency"]!.GetValue<string>() == "USD")!;
        if (buys.Length != 24 || canceled != 12 || fills.Count != 24 || fees != usd["totalCommissions"]!.GetValue<decimal>() ||
            rounded - fees != usd["totalPnl"]!.GetValue<decimal>() ||
            decimal.Round(10_000m + gross - fees, 2, MidpointRounding.ToEven) != usd["endingBalance"]!.GetValue<decimal>())
        {
            throw new InvalidDataException("USD fill reconciliation failed.");
        }

        Console.WriteLine("Matched the recorded run including orders, fills, balances and equity curves.");
        Console.WriteLine(FormattableString.Invariant($"Gross {gross} USD, fees {fees}, trade P&L {rounded - fees}."));
    }

    internal static void Run()
    {
        int count = 0;
        void Expect(bool ok, string name)
        {
            if (!ok)
            {
                throw new InvalidOperationException("Failed check: " + name);
            }

            count++;
        }

        static Auction Warm(bool turnover = true)
        {
            var a = new Auction(turnover);
            for (int i = 0; i < 12; i++)
            {
                a.Observe(new Candle(100, 101, 10), true);
            }

            return a;
        }

        var sweep = new Candle(96, 101, 12);
        var a = Warm();
        Expect(a.Observe(sweep, true) is null, "no entry on sweep bar");
        Expect(a.Observe(new Candle(101, 103, 5), true) is null, "partial turnover");
        Expect(a.Observe(new Candle(100, 102, 30), true) is null, "touch resets volume");
        Expect(a.Observe(new Candle(101, 103, 7), true) is null, "old volume forgotten");
        var plan = a.Observe(new Candle(101, 104, 5), true);
        // 12 BTC cleared. Risk per BTC = (104 - 96) + (104 + 96) / 1000 = 8.20.
        var expected = new Ticket(1.82926829m, 96, 104);
        Expect(plan == expected, "equality at deadline and manual sizing");
        Expect(expected.Target == 120m, "target from decision, independent of fill");
        Expect(!expected.IsIntact(96m) && !expected.IsIntact(95m), "entry invalid at or through stop");
        Expect(expected.IsIntact(96.01m), "intact above stop");
        Expect(Reclaim.ShouldExit(expected, 96, 1), "stop boundary");
        Expect(Reclaim.ShouldExit(expected, 120, 1), "target boundary");
        Expect(!Reclaim.ShouldExit(expected, 104, 10) && Reclaim.ShouldExit(expected, 104, 11), "time exit");
        Expect(Auction.Size(100, 99.99m)?.Quantity == 3m, "notional cap");
        Expect(Auction.Size(100, 99.99m, 1200m)?.Quantity == 12m, "initial cap comparison");
        Expect(Auction.Size(100, 100) is null, "invalid stop");

        foreach (var invalid in new[] { new Candle(96, 101, 50), new Candle(98, 100, 50) })
        {
            a = Warm();
            a.Observe(sweep, true);
            Expect(a.Observe(invalid, true) is null && a.Observe(new Candle(101, 103, 99), true) is null, "failed reclaim");
        }

        a = Warm();
        a.Observe(sweep, true);
        for (int i = 0; i < 4; i++)
        {
            Expect(a.Observe(new Candle(101, 102, 1), true) is null, "not enough volume");
        }

        Expect(a.Observe(new Candle(101, 102, 99), true) is null, "expired");
        a = Warm();
        a.Observe(sweep, true);
        a.Observe(new Candle(101, 102, 50), false);
        Expect(a.Observe(new Candle(101, 102, 50), true) is null, "unavailable clears pending setup");
        a = Warm(false);
        a.Observe(sweep, true);
        Expect(a.Observe(new Candle(101, 104, 1), true) == expected, "control without turnover");
        Console.WriteLine(FormattableString.Invariant($"{count} checks passed"));
    }
}
