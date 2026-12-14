// SPDX-License-Identifier: Apache-2.0
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Slx202;

internal static class Audit
{
    public static async Task VerifyAsync(BacktestRunConfig run, string first, string second, string submitted)
    {
        byte[] a = File.ReadAllBytes(first);
        byte[] b = File.ReadAllBytes(second);
        Console.WriteLine($"Raw CLI bytes identical: {a.AsSpan().SequenceEqual(b)}");
        var utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
        string expected = WithoutTimings(utf8.GetString(a));
        Check(expected == WithoutTimings(utf8.GetString(b)), "CLI replay mismatch.");
        string portable = expected.ReplaceLineEndings("\n");
        Check(portable == WithoutTimings(File.ReadAllText(submitted)).ReplaceLineEndings("\n"), "Submitted result differs.");
        Console.WriteLine($"Untimed LF SHA-256: {Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(portable)))}");

        var node = new BacktestNode();
        node.Registry.AddPlugin(new HyperliquidGtdStopBreakoutPlugin());
        using var engine = await node.BuildEngineAsync(run);
        var cfg = ((HyperliquidGtdStopBreakout)engine.ModuleHost.Strategies.Single()).Config;
        Check(run.End == cfg.SessionEnd && cfg.ManageGtdExpiry, "Window or GTD management mismatch.");

        // Use the uninterrupted order timestamps only to choose restart points.
        // Each cut is between market events, after the venue's acknowledgements.
        using var baseline = JsonDocument.Parse(a);
        var orders = baseline.RootElement.GetProperty("orders").EnumerateArray().ToArray();
        const long hour = UnixNanos.NanosPerHour;
        long ttl = cfg.TtlBars * cfg.Series.Spec.IntervalNanos;
        static long Created(JsonElement o) => o.GetProperty("createdTime").GetInt64();
        var entries = orders.Where(o => o.GetProperty("type").GetString() == "stopLimit");
        var exits = orders.Where(o => o.GetProperty("type").GetString() == "trailingStopMarket");
        long[] cuts =
        [
            run.Start!.Value.Value + 12 * hour,
            .. entries.Where(o => o.GetProperty("status").GetString() == "expired").Take(3).Select(o => Created(o) + ttl - hour),
            .. entries.Where(o => o.GetProperty("status").GetString() == "filled").Take(3).Select(o => Created(o) + hour),
            .. exits.Take(3).Select(o => Created(o) + hour),
            .. exits.Where(o => o.GetProperty("tsLast").GetInt64() > Created(o) + 8 * hour).Take(3).Select(o => Created(o) + 9 * hour),
        ];

        int resting = 0;
        int protectedPositions = 0;
        foreach (long cut in cuts.Order())
        {
            engine.Run(run.Start, new UnixNanos(cut), streaming: true);
            var current = engine.ModuleHost.Strategies.Single();
            Check(current.IsRunning, "Fault before checkpoint.");
            resting += engine.Cache.OrdersOpen().OfType<StopLimitOrder>().Count();
            protectedPositions += engine.Cache.OrdersOpen().OfType<TrailingStopMarketOrder>().Count();
            var before = current.Save();
            current.Stop();
            Check(engine.ModuleHost.RemoveStrategy(current.StrategyId), "Could not detach strategy.");
            var replacement = node.Registry.CreateStrategy(run.Strategies.Single());
            engine.AddStrategy(replacement);
            replacement.Load();
            var after = replacement.Save();
            Check(before.Count == after.Count && before.All(p => p.Value.AsSpan().SequenceEqual(after[p.Key])),
                "State did not round-trip.");
            replacement.Start();
        }

        engine.Run(run.Start, run.End);
        Console.WriteLine($"{cuts.Length} replacements, {resting} resting entries, {protectedPositions} active trails.");
        Check(cuts.Length == 13 && resting == 6 && protectedPositions == 6, "Missing checkpoint coverage.");
        var result = engine.GetResult();
        Check(WithoutTimings(ReportWriter.ToJson(result)) == expected, "Checkpoint replay mismatch.");
        CheckOrders(engine, result, cfg);
        CheckBalances(result);
    }

    private static string WithoutTimings(string json)
    {
        foreach (string key in new[] { "runStarted", "runFinished", "elapsedSeconds" })
        {
            var line = new Regex($"^  \"{key}\": [0-9.eE+-]+,\\r?\\n", RegexOptions.Multiline, TimeSpan.FromSeconds(2));
            Check(line.Count(json) == 1, $"Unexpected timing field {key}.");
            json = line.Replace(json, "");
        }

        return json;
    }

    private static void CheckOrders(BacktestEngine engine, BacktestResult result, HyperliquidGtdStopBreakoutConfig cfg)
    {
        var venue = engine.Exchanges.Values.Single();
        var all = engine.Cache.Orders();
        var entries = all.OfType<StopLimitOrder>().ToList();
        var exits = all.OfType<TrailingStopMarketOrder>().ToList();
        Check(result.FaultedStrategies.Count == 0 && result.Trades.OpenPositions == 0
            && result.Liquidations.Count == 0 && result.Participation.BoundedFills == 0
            && venue is { BarsNotWalked: 0, NextDueTime: null }
            && result.Accounts.Last().Locked == 0m
            && all.Count == entries.Count + exits.Count && all.All(o => o.IsClosed), "Unclean run.");

        int expired = 0;
        int lateCancels = all.Sum(o => o.Events.OfType<OrderCancelRejected>().Count());
        foreach (var order in entries)
        {
            var deadline = order.CreatedTime.AddNanos(cfg.Series.Spec.IntervalNanos * cfg.TtlBars);
            Check(order.TimeInForce == TimeInForce.Gtd && order.ExpireTime == deadline
                && order.TsSubmitted is not null && order.TsAccepted < deadline && !order.IsReduceOnly, "Invalid GTD order.");
            if (order.Status == OrderStatus.Expired)
            {
                Check(order.Events.OfType<OrderExpired>().Single().EventTime == deadline
                    && order.FilledQuantity.IsZero, "Wrong expiry time or quantity.");
                expired++;
                Check(order.Events.OfType<OrderCancelRejected>().Single().EventTime == deadline + venue.Config.LatencyModel!.CancelLatency,
                    "Unexpected cancel response.");
            }
            else
            {
                Check(order.Status == OrderStatus.Filled && order.Events.OfType<OrderFilled>().Single().EventTime < deadline
                    && order.Events.OfType<OrderTriggered>().Single().EventTime > order.CreatedTime, "Invalid entry fill.");
            }
        }

        int tightened = 0;
        foreach (var exit in exits)
        {
            Check(exit.IsReduceOnly && exit.Status == OrderStatus.Filled && exit.TrailingOffset > 0m, "Invalid exit.");
            var entry = entries.Single(o => o.Status == OrderStatus.Filled && o.TsClosed == exit.CreatedTime);
            decimal initial = new TrailingStopMarketOrder(exit.InitEvent).TriggerPrice!.Value.Value;
            Check(entry.Quantity == exit.Quantity && entry.Side != exit.Side
                && (exit.IsBuy ? initial > entry.AvgPx : initial < entry.AvgPx), "Missing hard stop.");
            decimal prior = initial;
            foreach (var update in exit.Events.OfType<OrderUpdated>())
            {
                decimal next = update.TriggerPrice!.Value.Value;
                Check(exit.IsBuy ? next <= prior : next >= prior, "Trail moved against the position.");
                prior = next;
            }

            if (prior != initial)
            {
                tightened++;
            }
        }

        Check(expired > 0 && expired == lateCancels && tightened > 0 && entries.Count - expired == exits.Count
            && result.Fills.Count == 2 * exits.Count, "Incomplete lifecycle.");
        Console.WriteLine($"GTD entries {entries.Count}, filled {entries.Count - expired}, expired {expired}, late cancel responses {lateCancels}.");
        Console.WriteLine($"Native exits {exits.Count}, tightened {tightened}, initial trigger {exits.Count - tightened}.");
    }

    private static void CheckBalances(BacktestResult result)
    {
        var stats = result.Currencies.Single();
        decimal peak = stats.StartingBalance;
        decimal drawdown = 0m;
        decimal funding = 0m;
        int i = 0;
        foreach (var point in result.EquityCurves[stats.Currency])
        {
            while (i < result.Funding.Count && result.Funding[i].Timestamp <= point.Timestamp)
            {
                funding += result.Funding[i++].Amount;
            }

            decimal equity = point.Equity + funding;
            peak = Math.Max(peak, equity);
            drawdown = Math.Max(drawdown, (peak - equity) / peak);
        }

        Check(i > 0 && i == result.Funding.Count && stats.StartingBalance + stats.TotalPnl + funding == stats.EndingBalance,
            "Funding does not reconcile to the flat account.");
        Console.WriteLine($"Funding {i} payments, net {funding} USDC. Drawdown including funding {100m * drawdown:F8}%.");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok)
        {
            throw new InvalidDataException(message);
        }
    }
}
