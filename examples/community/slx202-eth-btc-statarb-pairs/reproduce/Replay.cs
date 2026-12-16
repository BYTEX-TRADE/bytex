// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.EthBtcPairs;

internal static class Replay
{
    public static async Task Verify(BacktestRunConfig run)
    {
        BacktestNode node = new();
        new PairsPlugin().Register(node.Registry);
        using BacktestEngine normal = await node.BuildEngineAsync(run);
        normal.Run(run.Start, run.End);
        BacktestResult expected = normal.GetResult();
        if (expected.Iterations != 13158 || expected.FaultedStrategies.Count != 0 ||
            expected.Trades.OpenPositions != 0 || expected.Funding.Count == 0 || expected.Liquidations.Count != 0)
        {
            throw new InvalidDataException("Incomplete reference run.");
        }

        foreach (var group in normal.Cache.Orders().Where(o => o.IsReduceOnly).GroupBy(o => o.Tags.Single()))
        {
            Console.WriteLine($"{group.Key} exits on {group.Count()} legs.");
        }

        var bars = run.Data.Where(d => d.DataKind == "bars").ToArray();
        var rates = run.Data.Where(d => d.DataKind == "funding");
        using BacktestEngine reversed = await node.BuildEngineAsync(run with { Data = [bars[1], bars[0], .. rates] });
        reversed.Run(run.Start, run.End);
        Compare(normal, reversed, "Reversed bars");

        using BacktestEngine allReversed = await node.BuildEngineAsync(run with { Data = [.. run.Data.Reverse()] });
        allReversed.Run(run.Start, run.End);
        Compare(normal, allReversed, "Reversed bars and funding", reverseFunding: true);
        await CheckRestarts(node, run, normal);
        await CheckUnpaired(node, run, expected.Fills.First().EventTime);
        await CheckDrawdown(node, run);
    }

    private static async Task CheckRestarts(BacktestNode node, BacktestRunConfig run, BacktestEngine normal)
    {
        using BacktestEngine resumed = await node.BuildEngineAsync(run);
        int seen = 0, restored = 0, inPosition = 0;
        Exception? failure = null;
        // The low-priority observer runs after each individual strategy callback. This
        // keeps the engine and its equity sampling intact even when we stop between legs.
        foreach (var data in run.Data.Where(d => d.DataKind == "bars"))
        {
            resumed.TradingRuntime.MessageBus.Subscribe(Topics.Bars(data.CandleSeries!.Value), _ =>
            {
                seen++;
                bool holding = resumed.Cache.PositionsOpen().Count == 2;
                if (seen is 1 or 100 or 501 or 4386 or 8001 || (holding && inPosition < 3))
                {
                    try
                    {
                        Strategy old = resumed.ModuleHost.Strategies.Single();
                        var state = old.Save();
                        old.Stop();
                        if (!resumed.ModuleHost.RemoveStrategy(old.StrategyId))
                        {
                            throw new InvalidOperationException("Could not remove stopped strategy.");
                        }

                        Strategy fresh = node.Registry.CreateStrategy(run.Strategies.Single());
                        resumed.AddStrategy(fresh);
                        fresh.Load();
                        fresh.Start();
                        var after = fresh.Save();
                        if (state.Any(pair => !pair.Value.SequenceEqual(after[pair.Key])))
                        {
                            throw new InvalidDataException("Checkpoint bytes changed during restore.");
                        }

                        Console.WriteLine($"Restart at bar event {seen}, holding={holding}, between legs={seen % 2 == 1}");
                        restored++;
                        inPosition += holding ? 1 : 0;
                    }
                    catch (Exception error)
                    {
                        // The bus isolates handler exceptions. Surface them to the caller after Run.
                        failure ??= error;
                    }
                }
            }, priority: -1);
        }

        resumed.Run(run.Start, run.End);
        if (failure is not null || seen != 8772 || restored != 8 || inPosition < 3)
        {
            throw new InvalidDataException($"Replay saw {seen} bar events and {restored} restores.", failure);
        }

        Compare(normal, resumed, "Checkpoint replay");
    }

    private static void Compare(BacktestEngine normal, BacktestEngine other, string label, bool reverseFunding = false)
    {
        var final = normal.ModuleHost.Strategies.Single().Save();
        var actual = other.ModuleHost.Strategies.Single().Save();
        if (final.Any(item => !item.Value.SequenceEqual(actual[item.Key])))
        {
            throw new InvalidDataException($"{label} changed the final strategy state.");
        }

        BacktestResult x = normal.GetResult(), y = other.GetResult();
        if (reverseFunding)
        {
            // A payment produces an account event per leg. At a tie compare both signed
            // payments by market and the settled account after the last event at that time.
            static IEnumerable<FundingReportRow> Payments(BacktestResult r) =>
                r.Funding.OrderBy(f => f.Timestamp).ThenBy(f => f.MarketKey.Value, StringComparer.Ordinal);
            static IEnumerable<AccountReportRow> Balances(BacktestResult r) =>
                r.Accounts.GroupBy(a => a.Timestamp).Select(group => group.Last());
            if (!Payments(x).SequenceEqual(Payments(y)) || !Balances(x).SequenceEqual(Balances(y)))
            {
                throw new InvalidDataException("Funding reversal changed payments or settled balances.");
            }
        }

        using var a = JsonDocument.Parse(ReportWriter.ToJson(x));
        using var b = JsonDocument.Parse(ReportWriter.ToJson(y));
        foreach (JsonProperty field in a.RootElement.EnumerateObject())
        {
            if (reverseFunding && field.Name is ("accounts" or "funding"))
            {
                continue;
            }

            if (field.Name is not ("runStarted" or "runFinished" or "elapsedSeconds") &&
                field.Value.GetRawText() != b.RootElement.GetProperty(field.Name).GetRawText())
            {
                throw new InvalidDataException($"{label} changed {field.Name}.");
            }
        }

        Console.WriteLine($"{label} matched trading results and the final strategy state.");
    }

    private static async Task CheckUnpaired(BacktestNode node, BacktestRunConfig run, UnixNanos firstEntry)
    {
        // A separate adverse replay. Starve BTC of volume at the first entry only.
        using BacktestEngine test = await node.BuildEngineAsync(run);
        IData[] inputs = test.Data.Select(d => d is Bar b && b.EventTime == firstEntry &&
            b.CandleSeries == run.Data[1].CandleSeries ? b with { Volume = new Quantity(0.001m, 3) } : d).ToArray();
        test.ClearData();
        test.AddData(inputs);
        test.Run(run.Start, firstEntry);
        var r = test.GetResult();
        if (r.FaultedStrategies.Count != 0 || r.Trades.OpenPositions != 0 || r.Fills.Count != 2 ||
            r.Fills.Any(f => f.EventTime != firstEntry || f.MarketKey != r.Fills[0].MarketKey) ||
            r.Orders.Count(o => o.Status == OrderStatus.Canceled) != 1)
        {
            throw new InvalidDataException("Failed to neutralize a single-leg fill.");
        }

        Console.WriteLine("Canceled BTC entry left no ETH exposure at the end of the same timestamp.");
    }

    private static async Task CheckDrawdown(BacktestNode node, BacktestRunConfig run)
    {
        var definition = run.Strategies.Single();
        var settings = definition.Payload.Deserialize<EthBtcPairsConfig>(BytexJson.Strict)!;
        var tight = JsonSerializer.SerializeToElement(settings with { MaxDrawdown = 0.0001m }, BytexJson.Options);
        using BacktestEngine test = await node.BuildEngineAsync(run with { Strategies = [definition with { Payload = tight }] });
        test.Run(run.Start, run.End);
        var result = test.GetResult();
        if (result.FaultedStrategies.Count != 0 || result.Trades.OpenPositions != 0 || result.Fills.Count != 4 ||
            test.Cache.Orders().Count(o => o.Tags.Contains("DRAWDOWN")) != 2)
        {
            throw new InvalidDataException("Drawdown guard did not exit both legs and remain halted.");
        }

        Console.WriteLine("Tightened drawdown guard closed the first pair and blocked all later entries.");
    }
}
