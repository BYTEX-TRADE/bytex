// SPDX-License-Identifier: Apache-2.0
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.BybitCarry.Verification;

internal static class Replay
{
    public static async Task CheckAsync(string configPath, string first, string second)
    {
        byte[] a = await File.ReadAllBytesAsync(first);
        byte[] b = await File.ReadAllBytesAsync(second);
        Console.WriteLine($"Raw result bytes identical: {a.AsSpan().SequenceEqual(b)}");
        byte[] expected = WithoutTiming(a);
        Require(expected.AsSpan().SequenceEqual(WithoutTiming(b)), "CLI reports differ beyond wall-clock timing.");
        Console.WriteLine($"Excluding timing SHA-256 {Convert.ToHexStringLower(SHA256.HashData(expected))}");

        BacktestRunConfig run = JsonSerializer.Deserialize<BacktestRunConfig>(
            await File.ReadAllBytesAsync(configPath), BytexJson.Strict) ?? throw new JsonException();
        PluginRegistry registry = new();
        registry.AddPlugin(new BybitFundingCarryPlugin());
        BacktestNode node = new(registry);
        using BacktestEngine engine = await node.BuildEngineAsync(run);
        Strategy strategy = engine.TradingRuntime.ModuleHost.Strategies.Single();

        // Use the uninterrupted CLI report only to choose two points at which to replace the module.
        using JsonDocument report = JsonDocument.Parse(a);
        long paid = report.RootElement.GetProperty("funding")[0].GetProperty("timestamp").GetInt64();
        long closed = report.RootElement.GetProperty("positions")[0].GetProperty("tsClosed").GetInt64();
        foreach (long cut in new[] { paid, closed })
        {
            engine.Run(run.Start, new UnixNanos(cut), streaming: true);
            bool holding = cut == paid;
            Require(engine.Cache.PositionsOpenCount() == (holding ? 1 : 0), "Unexpected checkpoint position.");
            Require(engine.Cache.OrdersOpenCount() == (holding ? 1 : 0), "Unexpected checkpoint order count.");
            IDictionary<string, byte[]> saved = strategy.Save();
            strategy.Stop();
            Require(engine.TradingRuntime.ModuleHost.RemoveStrategy(strategy.StrategyId), "Removal failed.");
            strategy = registry.CreateStrategy(run.Strategies.Single());
            engine.AddStrategy(strategy);
            strategy.Load();
            IDictionary<string, byte[]> loaded = strategy.Save();
            Require(loaded.Count == saved.Count && saved.All(p => p.Value.AsSpan().SequenceEqual(loaded[p.Key])),
                "Checkpoint changed during restore.");
            strategy.Start();
            Console.WriteLine($"Replaced strategy at {new UnixNanos(cut)} with {engine.Cache.PositionsOpenCount()} open.");
        }

        engine.Run(run.Start, run.End);
        BacktestResult result = engine.GetResult();
        Require(WithoutTiming(Encoding.UTF8.GetBytes(ReportWriter.ToJson(result))).AsSpan().SequenceEqual(expected),
            "Restarted replay differs from uninterrupted CLI run.");
        using JsonDocument state = JsonDocument.Parse(strategy.Save()["bybit-carry-v1"]);
        int updates = state.RootElement.GetProperty("fundingUpdates").GetInt32();
        Require(updates == 2193 && updates == engine.Data.OfType<FundingRateUpdate>().Count(), "Missing funding callbacks.");
        Require(state.RootElement.GetProperty("closed").GetInt32() == result.Trades.ClosedPositions &&
            state.RootElement.GetProperty("netPricePnl").GetDecimal() == result.Currencies.Single().RealizedPnl,
            "Restored counters disagree with report.");
        Console.WriteLine($"Matched uninterrupted report with {updates} funding callbacks.");
        Reconcile(engine, result);
        await CheckControlsAsync(node, run, result.Trades.ClosedPositions);
    }

    private static async Task CheckControlsAsync(BacktestNode node, BacktestRunConfig run, int baseline)
    {
        BacktestRunConfig barsOnly = run with { Data = [run.Data.Single(d => d.DataKind == "bars")], OutputDirectory = null };
        BacktestResult control = await node.RunAsync(barsOnly);
        Require(control.Iterations == 17544 && control.FaultedStrategies.Count == 0 && control.TotalOrders == 0,
            "A bars-only replay must stay flat.");

        // Force the drawdown breaker to trip in the same market. Keep this stress case out of the submitted report.
        StrategyDefinition definition = run.Strategies.Single();
        BybitFundingCarryConfig settings = definition.Payload.Deserialize<BybitFundingCarryConfig>(BytexJson.Strict)!;
        var tight = settings with { DailyLossLimit = settings.RiskFraction, DrawdownLimit = settings.RiskFraction };
        StrategyDefinition stress = definition with { Payload = JsonSerializer.SerializeToElement(tight, BytexJson.Options) };
        using BacktestEngine engine = await node.BuildEngineAsync(run with { Strategies = [stress] });
        engine.Run(run.Start, run.End);
        BacktestResult limited = engine.GetResult();
        using JsonDocument state = JsonDocument.Parse(engine.TradingRuntime.ModuleHost.Strategies.Single().Save()["bybit-carry-v1"]);
        Require(limited.FaultedStrategies.Count == 0 && state.RootElement.GetProperty("halted").GetBoolean() &&
            limited.Trades.OpenPositions == 0 && limited.Trades.ClosedPositions > 0 && limited.Trades.ClosedPositions < baseline,
            "Tight drawdown control failed to halt and flatten.");
        Console.WriteLine($"No funding produced zero orders. Tight limits halted after {limited.Trades.ClosedPositions} positions.");
    }

    private static byte[] WithoutTiming(byte[] bytes)
    {
        // Work on whole lines only. No JSON reserialization, decimal conversion or newline normalization.
        string text = new UTF8Encoding(false, true).GetString(bytes);
        foreach (string key in new[] { "runStarted", "runFinished", "elapsedSeconds" })
        {
            Regex line = new($"^  \"{key}\": [0-9.]+,\r?\n", RegexOptions.Multiline, TimeSpan.FromSeconds(2));
            Require(line.Count(text) == 1, $"Expected one {key} line.");
            text = line.Replace(text, "");
        }

        return Encoding.UTF8.GetBytes(text);
    }

    private static void Reconcile(BacktestEngine engine, BacktestResult result)
    {
        Require(result.FaultedStrategies.Count == 0 && result.Liquidations.Count == 0 &&
            result.Trades.OpenPositions == 0 && result.Trades.LongPositions > 0 && result.Trades.ShortPositions > 0,
            "Expected both directions, a flat finish and no faults or liquidations.");
        Require(result.Orders.All(o => o.Status == OrderStatus.Filled ||
            (o.Type == OrderType.StopMarket && o.Status == OrderStatus.Canceled)), "Unexpected terminal order state.");
        Require(result.Orders.Count(o => o.Type == OrderType.StopMarket) == result.Trades.ClosedPositions,
            "Expected one protective stop per position.");

        var orders = result.Orders.ToDictionary(o => o.ClientOrderId);
        var prices = engine.Data.OfType<Bar>().ToDictionary(b => b.EventTime, b => b.Close.Value);
        var payments = result.Funding.ToDictionary(p => p.Timestamp);
        foreach (FillReportRow fill in result.Fills)
        {
            decimal fee = decimal.Round(fill.LastQty.Value * fill.LastPx.Value * 0.00055m, 8, MidpointRounding.ToEven);
            Require(fill.LiquiditySide == LiquiditySide.Taker && fee == fill.Commission.Amount,
                $"Unexpected commission for {fill.TradeId}.");
            if (orders[fill.ClientOrderId].Type == OrderType.Market)
            {
                decimal slip = fill.Side == OrderSide.Buy ? 0.1m : -0.1m;
                Require(fill.LastPx.Value == prices[fill.EventTime] + slip, $"Unexpected market price for {fill.TradeId}.");
            }
        }

        decimal Signed(FillReportRow f) => f.Side == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value;
        int count = 0;
        foreach (FundingRateUpdate rate in engine.Data.OfType<FundingRateUpdate>())
        {
            // Resting stops execute on the bar before settlement. Discretionary orders at the same time come later.
            UnixNanos t = rate.EventTime;
            decimal btc = result.Fills.Where(f => f.EventTime < t ||
                (f.EventTime == t && orders[f.ClientOrderId].Type == OrderType.StopMarket)).Sum(Signed);
            if (btc == 0m || rate.Rate == 0m)
            {
                Require(!payments.ContainsKey(t), $"Spurious payment at {t}.");
                continue;
            }

            FundingReportRow p = payments[t];
            decimal expected = decimal.Round(-btc * prices[t] * rate.Rate, 8, MidpointRounding.ToEven);
            Require(p.Rate == rate.Rate && p.Price == prices[t] && p.Quantity == btc && p.Amount == expected,
                $"Incorrect payment at {t}.");
            count++;
        }

        CurrencyStatistics stats = result.Currencies.Single();
        decimal gross = result.Fills.Sum(f => -Signed(f) * f.LastPx.Value);
        decimal fees = result.Fills.Sum(f => f.Commission.Amount);
        decimal carry = payments.Values.Sum(p => p.Amount);
        Require(count > 0 && count == payments.Count && fees == stats.TotalCommissions &&
            gross - fees == stats.RealizedPnl && stats.StartingBalance + gross - fees + carry == stats.EndingBalance,
            "Price, fees and funding do not reconcile.");
        Console.WriteLine($"Gross {gross}, fees {fees}, funding {carry} across {count} payments, ending USDT {stats.EndingBalance}.");

        decimal peak = stats.StartingBalance, accrued = 0m, worst = 0m, percent = 0m;
        foreach (EquityPoint point in result.EquityCurves.Single().Value)
        {
            accrued += payments.GetValueOrDefault(point.Timestamp)?.Amount ?? 0m;
            decimal equity = point.Equity + accrued;
            peak = Math.Max(peak, equity);
            worst = Math.Max(worst, peak - equity);
            percent = Math.Max(percent, (peak - equity) * 100m / peak);
        }

        Console.WriteLine($"Funding-inclusive maximum drawdown {worst} USDT ({percent}%).");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidDataException(message);
        }
    }
}
