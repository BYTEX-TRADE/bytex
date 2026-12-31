using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Examples;
using Microsoft.Extensions.Logging;
using TwinTape;

using System.Text.Json;

if (args.Length > 0 && args[0] is "--study" or "--spot")
{
    Study.Write(args[1], args[0] == "--spot");
    return;
}

var rows = from scenario in Experiment.Scenarios
           from guard in new[] { false, true }
           select Experiment.Run(scenario, guard);
Console.WriteLine(JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
if (args.Contains("--catalog"))
{
    MarketArchiveWriter.Write();
}

public static class MarketArchiveWriter
{
    public static void Write()
    {
        var archive = new Bytex.Data.MarketArchive("catalog");
        archive.WriteInstrumentsAsync([Experiment.Primary, Experiment.Reference]).GetAwaiter().GetResult();
        foreach (var group in Experiment.Data("recovery").GroupBy(b => b.CandleSeries))
        {
            archive.WriteBarsAsync(group.ToArray()).GetAwaiter().GetResult();
        }
    }
}

public sealed class TrialTape(TapeConfig config, bool spike, HashSet<long>? mask) : Tape(config)
{
    protected override bool Veto(long second, string health) => mask?.Contains(second) ?? base.Veto(second, health);

    protected override decimal Observe(Bar bar) => spike && bar.EventTime.ToSeconds() == Experiment.Start + 180
        ? bar.Open.Value * 1.02m : base.Observe(bar);
}

public static class Experiment
{
    public const long Start = 1735689600;
    public static readonly CurrencyPair Primary = TestData.BtcUsdt();
    public static readonly CurrencyPair Reference = TestData.BtcUsdt(new Venue("REF"));
    public static readonly string[] Scenarios = ["clean", "spike", "stale", "missing", "duplicate", "reordered",
        "partial", "interruption", "recovery", "exit-outage", "joint-rally", "basis", "disagreement", "repeat-primary"];

    private static CandleSeries Series(Instrument instrument) =>
        new(instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));

    private static Bar Candle(Instrument instrument, int minute, decimal open, decimal close, long delay)
    {
        var timestamp = new UnixNanos((Start + minute * 60) * 1_000_000_000L);
        return new Bar(Series(instrument), instrument.MakePrice(open), instrument.MakePrice(Math.Max(open, close)),
            instrument.MakePrice(Math.Min(open, close)), instrument.MakePrice(close), instrument.MakeQuantity(2m),
            timestamp, timestamp.AddNanos(delay));
    }

    public static IEnumerable<Bar> Data(string scenario)
    {
        for (int i = 1; i <= 6; i++)
        {
            decimal peak = i is 3 or 4 ? scenario switch
            {
                "spike" => 50050m,
                "joint-rally" => 51500m,
                _ => 50500m
            } : 50500m;
            decimal open = i % 2 == 1 ? 50000m : peak;
            decimal close = i % 2 == 1 ? peak : 50000m;
            // A gap up followed by a red bar makes this exit profitable despite the reversal.
            if (i == 4 && scenario is "basis" or "joint-rally")
            {
                open = peak + 500m;
                close = peak + 400m;
            }
            bool absent = scenario switch
            {
                "interruption" => true,
                "exit-outage" => i >= 2,
                "recovery" => i is 2 or 3 or 4,
                "partial" => i is 1 or 5,
                "missing" => i == 3,
                _ => false
            };
            if (!absent)
            {
                decimal basis = scenario == "basis" && i == 3 ? 200m : 1m;
                var other = Candle(Reference, i, scenario == "disagreement" && i == 3 ? 50400m : open + basis,
                    close + basis, scenario == "stale" && i == 3 ? 2_000_000_000 : 0);
                yield return other;
                if (i == 3 && scenario == "duplicate") { yield return other; }
                if (i == 3 && scenario == "reordered")
                {
                    yield return Candle(Reference, 2, 50501, 50001, 60_500_000_000);
                }
            }

            var primary = Candle(Primary, i, open, close, 1_000_000_000);
            yield return primary;
            if (i == 3 && scenario == "repeat-primary") { yield return primary; }
        }
    }

    public static object Run(string scenario, bool guard, bool reverse = false)
    {
        var (strategy, result) = Execute(scenario, guard, Data(scenario), 6, reverse);
        var stats = result.Currencies.Single(c => c.Currency == Currencies.USDT);
        return new
        {
            input = Data(scenario).OrderBy(b => b.CreatedTime).Select(b => new { venue = b.CandleSeries.MarketKey.Venue.ToString(),
                end = b.EventTime.ToSeconds(), arrivalMs = b.CreatedTime.ToMilliseconds(), open = b.Open.Value, close = b.Close.Value }),
            scenario, guard, strategy.Decisions, strategy.DuplicatePrimaries, result.TotalOrders,
            fills = result.Fills.Select(f => new { side = f.Side.ToString(), price = f.LastPx.Value,
                quantity = f.LastQty.Value, fee = f.Commission.Amount, second = f.EventTime.ToSeconds() }),
            stats.StartingBalance, stats.EndingBalance, stats.TotalCommissions, stats.ReturnPercent,
            stats.MaxDrawdown, stats.MaxDrawdownPercent,
            equity = result.EquityCurves[Currencies.USDT].Select(p => new { second = p.Timestamp.ToSeconds(), p.Equity })
        };
    }

    public static (Tape Strategy, BacktestResult Result) Execute(string scenario, bool guard, IEnumerable<Bar> bars,
        int expected, bool reverse = false, HashSet<long>? mask = null, LatencyModel? latency = null)
    {
        using var logs = LoggerFactory.Create(_ => { });
        using var engine = new BacktestEngine(new BacktestEngineConfig(), logs);
        foreach (var instrument in new[] { Primary, Reference })
        {
            engine.AddInstrument(instrument);
            engine.AddVenue(new SimulatedVenueConfig
            {
                Venue = instrument.Id.Venue,
                AccountType = AccountType.Cash,
                LatencyModel = latency,
                StartingBalances = [new Money(5000m, Currencies.USDT)]
            });
        }

        var config = new TapeConfig
        {
            StrategyId = new StrategyId("TwinTape-001"), Primary = Series(Primary), Reference = Series(Reference), Guard = guard
        };
        Tape strategy = mask != null || scenario == "spike" ? new TrialTape(config, scenario == "spike", mask) : new Tape(config);
        engine.AddStrategy(strategy);
        engine.AddData((reverse ? bars.Reverse() : bars).Cast<IData>());
        engine.Run();
        var result = engine.GetResult();
        if (result.FaultedStrategies.Count != 0 || strategy.Decisions.Count != expected)
        {
            throw new InvalidOperationException(scenario);
        }

        return (strategy, result);
    }
}
