using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Xunit;
using Xunit.Abstractions;

namespace Bytex.Documents.Tests;

public sealed class ReferenceCorrectionTests(ITestOutputHelper output)
{
    internal static string FillDigest(IEnumerable<FillReportRow> fills)
    {
        StringBuilder text = new();
        foreach (var f in fills)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"{f.EventTime.Value}|{f.MarketKey.Value}|{f.StrategyId.Value}|{f.Side}|{f.LastQty.Value:G29}|{f.LastPx.Value:G29}|{f.Commission.Amount:G29}|{f.Commission.Currency.Code}|{f.LiquiditySide}\n");
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    // Reconstruct the long-only spot ledger from executions. A sale releases a proportional
    // share of the remaining acquisition cost, without rounding each release to the settlement precision.
    private static (decimal Exact, decimal PerSale) Realized(IEnumerable<FillReportRow> fills)
    {
        decimal quantity = 0, cost = 0, cash = 0, legacy = 0, complete = 0;
        foreach (var f in fills)
        {
            decimal size = f.LastQty.Value;
            decimal notional = size * f.LastPx.Value;
            Assert.Equal("USDT", f.Commission.Currency.Code);
            if (f.Side == OrderSide.Buy)
            {
                quantity += size;
                cost += notional;
                cash -= notional;
            }
            else
            {
                Assert.InRange(size, .000001m, quantity);
                decimal released = size == quantity ? cost : cost * size / quantity;
                quantity -= size;
                cost -= released;
                cash += notional;
                legacy += decimal.Round(notional - released, 8, MidpointRounding.ToEven);
            }

            cash -= f.Commission.Amount;
            legacy -= f.Commission.Amount;
            if (quantity == 0)
            {
                complete += decimal.Round(cash, 8, MidpointRounding.ToEven);
                cash = 0;
            }
        }

        return (complete + decimal.Round(cash + cost, 8, MidpointRounding.ToEven), legacy);
    }

    private static bool Confirmed(IReadOnlyList<Bar> bars, int entry)
    {
        // Each of the last three closes is compared with its OWN preceding forty lows.
        for (int i = entry - 2; i <= entry; i++)
        {
            if (i < 40 || bars[i].Close.Value <= bars.Skip(i - 40).Take(40).Min(bar => bar.Low.Value)) { return false; }
        }
        return true;
    }

    // Client order IDs contain the run identity. Bind fills to their originating order by
    // ordinal, preserving every price, quantity, fee, timestamp and economic status.
    internal static string OrderDigest(IReadOnlyList<OrderReportRow> orders, IReadOnlyList<FillReportRow> fills)
    {
        StringBuilder text = new();
        var ordinal = orders.Select((o, i) => (o.ClientOrderId, i)).ToDictionary(x => x.ClientOrderId, x => x.i);
        foreach (var o in orders)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"{o.CreatedTime.Value}|{o.TsLast.Value}|{o.StrategyId.Value}|{o.MarketKey.Value}|{o.Side}|{o.Type}|{o.Status}|{o.TimeInForce}|{o.Quantity.Value:G29}|{o.FilledQuantity.Value:G29}|{o.AvgPx:G29}|{o.Price?.Value:G29}|{o.TriggerPrice?.Value:G29}|{o.Slippage:G29}\n");
        }
        foreach (var f in fills) { text.AppendLine(ordinal[f.ClientOrderId].ToString(CultureInfo.InvariantCulture)); }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString().ReplaceLineEndings("\n"))));
    }

    private static void VerifyStops(BacktestResult result, IReadOnlyList<Bar> bars, string name)
    {
        // A stop consumes only the remaining ten percent volume allowance on the trigger bar.
        // Its unfilled part remains a market order at later opens, even above the original trigger.
        var index = bars.Select((b, i) => (b.EventTime, i)).ToDictionary(x => x.EventTime, x => x.i);
        List<int> partial = [];
        foreach (var stop in result.Orders.Where(o => o.Type == OrderType.StopMarket && o.FilledQuantity.Value > 0))
        {
            Assert.Equal(OrderSide.Sell, stop.Side);
            var sales = result.Fills.Where(f => f.ClientOrderId == stop.ClientOrderId).ToArray();
            Assert.Equal(stop.FilledQuantity.Value, sales.Sum(f => f.LastQty.Value));
            if (sales.Length <= 1) { continue; }
            var trigger = stop.TriggerPrice!.Value.Value;
            int first = index[sales[0].EventTime];
            partial.Add(first);
            decimal remaining = stop.Quantity.Value;
            for (int j = 0; j < sales.Length; j++)
            {
                var fill = sales[j];
                var bar = bars[first + j];
                Assert.Equal(bar.EventTime, fill.EventTime);
                decimal budget = decimal.Floor(bar.Volume.Value * 100_000m) / 1_000_000m;
                decimal other = result.Fills.Where(f => f.EventTime == bar.EventTime && f.ClientOrderId != stop.ClientOrderId)
                    .Sum(f => f.LastQty.Value);
                Assert.Equal(Math.Min(budget - other, remaining), fill.LastQty.Value);
                remaining -= fill.LastQty.Value;
                if (j == 0 && first != 2441)
                {
                    Assert.True(bar.Low.Value <= trigger);
                    Assert.Equal(Math.Min(trigger, bar.Open.Value), fill.LastPx.Value);
                }
                else
                {
                    if (j == 0)
                    {
                        // Crossing and execution are distinct. Follow the entire window from
                        // bracket creation through the first capacity left after matching buys.
                        int created = index[stop.CreatedTime];
                        int crossed = Enumerable.Range(created, first - created + 1)
                            .First(i => bars[i].Low.Value <= trigger);
                        Assert.Equal(2431, crossed);
                        Assert.Equal(52555.16m, trigger);
                        Assert.Equal(52543.90m, bars[crossed].Low.Value);
                        for (int i = crossed; i < first; i++)
                        {
                            var prior = bars[i];
                            var buy = Assert.Single(result.Fills, f => f.EventTime == prior.EventTime);
                            Assert.Equal(OrderSide.Buy, buy.Side);
                            Assert.Equal(decimal.Floor(prior.Volume.Value * 100_000m) / 1_000_000m, buy.LastQty.Value);
                        }
                        Assert.Equal(.910144m, budget);
                        Assert.Equal(.781588m, other);
                        Assert.Equal(.128556m, fill.LastQty.Value);
                        Assert.True(bar.Low.Value > trigger);
                    }
                    Assert.Equal(bar.Open.Value, fill.LastPx.Value);
                }
            }
            Assert.Equal(0m, remaining);
        }
        Assert.Equal(name == "support-bounce" ? new[] { 360, 475 } : new[] { 98, 485, 686, 2441 }, partial);
    }

    [Theory]
    [InlineData("breakout-retest")]
    [InlineData("support-bounce")]
    public void Reconcile_cash_costs_and_entry_rules_against_the_fills(string name)
    {
        var result = Fixtures.RunBacktest(Fixtures.Example(name)).Result;
        bool breakout = name == "breakout-retest";
        ReferenceBacktestTests.VerifyTrace(breakout, result.Orders, result.Fills);
        // Bind this independently run ledger to the same trace even if all cash flows match.
        var first = result.Fills[0];
        var initialOrder = result.Orders[0];
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ReferenceBacktestTests.VerifyTrace(breakout,
            result.Orders, [first with { EventTime = first.EventTime.AddNanos(1) }, .. result.Fills.Skip(1)]));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ReferenceBacktestTests.VerifyTrace(breakout,
            [initialOrder with { TsLast = initialOrder.TsLast.AddNanos(1) }, .. result.Orders.Skip(1)], result.Fills));
        var stats = result.Currencies.Single(c => c.Currency.Code == "USDT");
        var pnl = Realized(result.Fills);
        var instrument = Fixtures.BtcUsdt();
        var bars = Fixtures.RandomWalkBars(instrument, Fixtures.MinuteBars(instrument), 3000);
        output.WriteLine($"{name} iterations={result.Iterations} orders={OrderDigest(result.Orders, result.Fills)} events={result.TotalEvents} fills={FillDigest(result.Fills)}");
        Assert.Empty(result.FaultedStrategies);
        Assert.Equal(pnl.Exact, stats.RealizedPnl);
        Assert.Equal(result.Fills.Sum(f => f.Commission.Amount), stats.TotalCommissions);
        decimal cash = 1_000_000m, units = 0m, peak = cash, drawdown = 0m;
        int next = 0;
        foreach (var bar in bars)
        {
            while (next < result.Fills.Count && result.Fills[next].EventTime == bar.EventTime)
            {
                var fill = result.Fills[next++];
                decimal quantity = fill.LastQty.Value;
                decimal amount = quantity * fill.LastPx.Value;
                decimal fee = decimal.Round(amount * .001m, 8, MidpointRounding.ToEven);
                Assert.Equal(fee, fill.Commission.Amount);
                cash += (fill.Side == OrderSide.Buy ? -amount : amount) - fee;
                units += fill.Side == OrderSide.Buy ? quantity : -quantity;
                Assert.True(units >= 0m);
            }

            decimal equity = cash + units * bar.Close.Value;
            peak = Math.Max(peak, equity);
            drawdown = Math.Max(drawdown, peak - equity);
        }
        Assert.Equal(result.Fills.Count, next);
        Assert.Equal(cash, stats.EndingBalance);
        Assert.Equal(drawdown, stats.MaxDrawdown);
        if (breakout)
        {
            Assert.Equal(28.837179m, result.Currencies.Single(c => c.Currency.Code == "BTC").EndingBalance);
            Assert.Equal(54430.85m, bars[^1].Close.Value);
            Assert.Equal(25692.44248419m, cash + units * bars[^1].Close.Value - 1_000_000m);
            Assert.Equal(25692.44248419m, stats.TotalPnl);
        }
        if (name == "support-bounce")
        {
            // Bracket children and parent share a creation time. The order report can
            // sort children before their parent, so measure elapsed closes from executions.
            var index = bars.Select((b, i) => (b.EventTime, i)).ToDictionary(x => x.EventTime, x => x.i);
            foreach (var order in result.Orders.Where(o => o.Side == OrderSide.Buy && o.FilledQuantity.Value > 0))
            {
                int entry = index[order.CreatedTime];
                int previousExit = result.Fills.Where(f => f.Side == OrderSide.Sell && f.EventTime <= order.CreatedTime)
                    .Select(f => index[f.EventTime]).DefaultIfEmpty(-1).Max();
                Assert.True(entry >= previousExit + 3, $"Only {entry - previousExit} active closes at {entry}.");
                Assert.True(Confirmed(bars, entry), $"Hold at {entry} was not confirmed.");
            }
            Assert.All(new[] { 82, 153, 467, 474, 486, 502, 552 }, index => Assert.False(Confirmed(bars, index)));
        }
        VerifyStops(result, bars, name);
    }
}
