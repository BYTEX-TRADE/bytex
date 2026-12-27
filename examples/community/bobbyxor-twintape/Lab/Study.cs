using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using TwinTape;


public static class Study
{
    public static HashSet<long> Sample(long[] candidates, int count, int seed)
    {
        long[] shuffled = (long[])candidates.Clone();
        new Random(seed).Shuffle(shuffled.AsSpan());
        return shuffled.Take(count).ToHashSet();
    }

    private static IEnumerable<Bar> History(string path, Instrument instrument, int delay)
    {
        CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        foreach (string line in File.ReadLines(path))
        {
            var fields = line.Split(',');
            var end = new UnixNanos(long.Parse(fields[0], CultureInfo.InvariantCulture) * 1_000_000_000L);
            decimal Read(int i) => decimal.Parse(fields[i], CultureInfo.InvariantCulture);
            yield return new Bar(series, instrument.MakePrice(Read(1)), instrument.MakePrice(Read(2)),
                instrument.MakePrice(Read(3)), instrument.MakePrice(Read(4)), instrument.MakeQuantity(Read(5)),
                end, end.AddNanos(delay));
        }
    }

    private static object Compare(string scenario, Bar[] bars, int count)
    {
        var (guard, target) = Experiment.Execute(scenario, true, bars, count);
        var candidates = guard.Decisions.Where(d => d.Candidate).ToArray();
        var times = candidates.Select(d => d.Second).ToArray();
        int budget = candidates.Count(d => d.Health != "confirmed");
        int targetBlocks = candidates.Count(d => d.Action == "block");
        object? Run(int seed)
        {
            var mask = seed > 0 ? Sample(times, budget, seed) : null;
            var (tape, result) = Experiment.Execute(scenario, seed == 0, bars, count, mask: mask);
            var stats = result.Currencies.Single(c => c.Currency == Currencies.USDT);
            var actions = tape.Decisions.Where(d => d.Candidate).ToArray();
            if (!actions.Select(d => d.Second).SequenceEqual(times) || result.Fills.Count != result.TotalOrders ||
                result.Fills.Sum(f => (f.Side == OrderSide.Buy ? 1 : -1) * f.LastQty.Value) != 0)
            {
                throw new InvalidOperationException(scenario);
            }

            // Condition on realized activity only. Never select by performance.
            if (seed > 0 && (result.TotalOrders != target.TotalOrders ||
                actions.Count(d => d.Action == "block") != targetBlocks))
            {
                return null;
            }

            return new
            {
                seed, stats.EndingBalance, stats.MaxDrawdown, stats.ReturnPercent, stats.TotalCommissions,
                result.TotalOrders, actions = actions.Select(d => d.Action),
                blocked = actions.Count(d => d.Action == "block"),
                vetoes = mask?.Order().ToArray() ?? (seed == 0 ?
                    candidates.Where(d => d.Health != "confirmed").Select(d => d.Second).ToArray() : []),
                fills = result.Fills.Select(f => new { second = f.EventTime.ToSeconds(), price = f.LastPx.Value,
                    amount = f.LastQty.Value * (f.Side == OrderSide.Buy ? 1 : -1), fee = f.Commission.Amount })
            };
        }

        var runs = Enumerable.Range(-1, 502).Select(Run).OfType<object>().Take(18).ToArray();
        if (runs.Length != 18)
        {
            throw new InvalidOperationException("Insufficient activity-matched controls");
        }

        return new { scenario, count, budget, candidates, runs };
    }

    public static void Write(string folder, bool spot)
    {
        var bars = History(Path.Combine(folder, "Binance.bars"), Experiment.Primary, 1_000_000_000)
            .Concat(History(Path.Combine(folder, "Bybit.bars"), Experiment.Reference, 0)).ToArray();
        if (spot)
        {
            Console.WriteLine(JsonSerializer.Serialize(new[] { Compare("spot", bars, 10080) }));
            return;
        }

        var studies = Experiment.Scenarios.Select(s => Compare(s, Experiment.Data(s).ToArray(), 6))
            .Append(Compare("history", bars, 10080));
        Console.WriteLine(JsonSerializer.Serialize(studies));
    }
}
