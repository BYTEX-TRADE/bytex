using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;

namespace Sireadell.ShuffleTest.Tool;

/// <summary>One mark: what was asked, what was found, and whether that is enough.</summary>
public readonly record struct Mark(int Number, bool Passed, string Finding);

/// <summary>Marks 2 to 6 of the README, set before the first run. Mark 1 is <see cref="Calibrate"/>.</summary>
public static class Judge
{
    public const int FewestTrades = 40;
    public const int Placebos = 20;
    public const int PlacebosToBeat = 19;
    public const decimal LargestFallAllowed = 0.15m;

    /// <summary>2023-01-01 00:00 UTC. A trade belongs to the half it was opened in.</summary>
    public const long SecondHalf = 1_672_531_200_000_000_000L;

    public static int Run(Dictionary<string, string> options)
    {
        using JsonDocument batch = JsonDocument.Parse(File.ReadAllText(Program.Required(options, "batch")));
        string reports = Program.Required(options, "reports");
        JsonElement run = batch.RootElement.GetProperty("run");
        string runId = run.GetProperty("engine").GetProperty("runId").GetString()!;
        (IReadOnlyList<Bar> bars, Instrument pair, Settings settings) = Check.Inputs(run, options);

        Replay? gate = null;
        Replay? off = null;
        List<Replay> placebos = [];
        int index = 0;
        foreach (JsonElement set in batch.RootElement.GetProperty("parameterSets").EnumerateArray())
        {
            Settings own = settings.With(set.GetProperty("values"));
            Replay replay = Replay.Load(Path.Combine(reports, Program.Text($"{runId}-{index:000}"), "result.json"), bars, pair, own);
            Console.WriteLine(Program.Text($"run {index:000}: {own.Mode}, seed {own.Seed}"));
            Check.Print(replay);
            Console.WriteLine(Program.Text($"average trade {Average(replay.Trades):0.0000} of its own starting risk"));
            if (!replay.Agrees)
            {
                Console.Error.WriteLine("The replay does not agree with this result, so nothing is judged.");
                return 2;
            }

            switch (own.Mode)
            {
                case "gate":
                    gate = replay;
                    break;
                case "off":
                    off = replay;
                    break;
                default:
                    placebos.Add(replay);
                    break;
            }

            index++;
        }

        if (gate is null || off is null || placebos.Count != Placebos)
        {
            throw new InvalidOperationException($"The batch must hold one gate run, one off run and {Placebos} placebo runs.");
        }

        (decimal hold, decimal holdFall) = BuyAndHold(bars, gate.AverageExposure, gate.StartingCash, pair.TakerFee);
        Console.WriteLine(Program.Text($"buy and hold with {100m * gate.AverageExposure:0.0} % of the cash (the strategy's average exposure): return {100m * hold:0.00} %, largest fall {100m * holdFall:0.00} %"));

        IReadOnlyList<Mark> marks = Marks(gate.Trades, off.Trades, [.. placebos.Select(p => p.Trades)], gate.LargestFall);
        foreach (Mark mark in marks)
        {
            Console.WriteLine($"{Check.Word(mark.Passed)} mark {mark.Number}, {mark.Finding}");
        }

        if (!marks[0].Passed)
        {
            Console.WriteLine($"VERDICT: cannot tell, fewer than {FewestTrades} closed trades");
            return 1;
        }

        bool all = marks.All(m => m.Passed);
        Console.WriteLine(all ? "VERDICT: marks 2 to 6 are all met" : "VERDICT: not shown to work, at least one mark is missed");
        return all ? 0 : 1;
    }

    /// <summary>Marks 2 to 6, from the trades alone.</summary>
    public static IReadOnlyList<Mark> Marks(
        IReadOnlyList<Trade> gate, IReadOnlyList<Trade> off, IReadOnlyList<IReadOnlyList<Trade>> placebos, decimal largestFall)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(off);
        ArgumentNullException.ThrowIfNull(placebos);

        // A run without trades has no average. It is never counted as beaten, and it never passes.
        decimal? own = Average(gate);
        decimal? other = Average(off);
        int beaten = placebos.Count(p => own > Average(p));
        (bool firstOk, string first) = Half("before 2023", gate.Where(t => t.EntryAt < SecondHalf), off.Where(t => t.EntryAt < SecondHalf));
        (bool secondOk, string second) = Half("from 2023", gate.Where(t => t.EntryAt >= SecondHalf), off.Where(t => t.EntryAt >= SecondHalf));

        return
        [
            new Mark(2, gate.Count >= FewestTrades, Program.Text($"closed trades: {gate.Count} (at least {FewestTrades} wanted)")),
            new Mark(3, own > 0m, Program.Text($"average trade after fees: {own:0.0000} of its own starting risk (above 0 wanted)")),
            new Mark(4, own > other && beaten >= PlacebosToBeat, Program.Text($"against the controls: off averages {other:0.0000}, and {beaten} of {placebos.Count} placebos are beaten (off and at least {PlacebosToBeat} of {Placebos} wanted)")),
            new Mark(5, firstOk && secondOk, $"each half on its own: {first}; {second}"),
            new Mark(6, largestFall < LargestFallAllowed, Program.Text($"largest fall of equity: {100m * largestFall:0.00} % (under {100m * LargestFallAllowed:0} % wanted)")),
        ];
    }

    private static (bool Passed, string Finding) Half(string name, IEnumerable<Trade> gate, IEnumerable<Trade> off)
    {
        decimal? own = Average([.. gate]);
        decimal? other = Average([.. off]);
        return (own > 0m && own > other, Program.Text($"{name} {own:0.0000} against {other:0.0000} for off"));
    }

    private static decimal? Average(IReadOnlyList<Trade> trades) => trades.Count == 0 ? null : trades.Average(t => t.Units);

    /// <summary>Buys once at the first open with a fixed share of the cash, pays one fee and never sells.</summary>
    public static (decimal Return, decimal LargestFall) BuyAndHold(IReadOnlyList<Bar> bars, decimal share, decimal startingCash, decimal fee)
    {
        ArgumentNullException.ThrowIfNull(bars);
        decimal spent = startingCash * share;
        decimal coin = spent / bars[0].Open.Value;
        decimal cash = startingCash - spent - (spent * fee);
        decimal best = startingCash;
        decimal worst = 0m;
        decimal value = startingCash;
        foreach (Bar bar in bars)
        {
            value = cash + (coin * bar.Close.Value);
            best = Math.Max(best, value);
            worst = Math.Max(worst, (best - value) / best);
        }

        return ((value / startingCash) - 1m, worst);
    }
}
