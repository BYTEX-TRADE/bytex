using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Data;

namespace FixedForFloating.Tool;

/// <summary>Runs the shipped configuration beside its controls and neighbours and prints one table row for each.</summary>
internal static class Study
{
    /// <summary>A change to the shipped run: strategy parameters, and the venue's charge per fill if it differs.</summary>
    private sealed record Variant(string Name, decimal? ChargedPerFill = null, params (string Parameter, JsonNode Value)[] Changes);

    /// <summary>
    /// Without the account halt. A halt is permanent, so a control that trips it early would be compared over a few
    /// months instead of the whole window.
    /// </summary>
    private static readonly Variant[] Controls =
    [
        new("shipped rule, no halt", null, ("maxDrawdown", 1m)),
        new("always receive floating", null, ("maxDrawdown", 1m), ("entryHurdle", -10m), ("exitBand", 10m)),
        new("trailing funding, no reversion", null, ("maxDrawdown", 1m), ("fundingHalfLifeDays", 1_000_000m)),
        new("both directions", null, ("maxDrawdown", 1m), ("allowPayFloating", true)),
    ];

    /// <summary>The rule keeps assuming 10 bp; only what the venue charges changes.</summary>
    private static readonly Variant[] Costs =
    [
        new("5 bp charged per fill", 0.0005m),
        new("10 bp (as shipped)", 0.0010m),
        new("15 bp", 0.0015m),
        new("20 bp (double cost)", 0.0020m),
        new("25 bp", 0.0025m),
        new("plain market orders, 5 bp fee", 0.0005m, ("execution", "market")),
    ];

    private static readonly Variant[] Neighbours =
    [
        .. new[] { 7m, 10m, 21m, 28m }.Select(x => new Variant($"half-life {x} days", null, ("fundingHalfLifeDays", x))),
        .. new[] { 7, 28 }.Select(x => new Variant($"look-back {x} days", null, ("fundingLookbackDays", x))),
        .. new[] { 0m, 0.0025m, 0.0075m, 0.01m }.Select(x => new Variant($"entry hurdle {x * 100m:0.##}%", null, ("entryHurdle", x))),
        .. new[] { 0m, 0.002m, 0.006m, 0.008m }.Select(x => new Variant($"exit band {x * 100m:0.##}%", null, ("exitBand", x))),
        .. new[] { 2, 5, 7 }.Select(x => new Variant($"leave {x} days before expiry", null, ("exitDaysBeforeExpiry", x))),
        .. new[] { 5, 9, 13, 17, 21 }.Select(x => new Variant($"decide at {x:00}:00 UTC", null, ("decisionHourUtc", x))),
        .. new[] { 0.02m, 0.05m }.Select(x => new Variant($"swap stop {x * 100m:0}%", null, ("swapStop", x))),
    ];

    public static async Task<int> RunAsync(string configPath, string window)
    {
        bool development = window == "development";
        BacktestRunConfig shipped = JsonSerializer.Deserialize<BacktestRunConfig>(await File.ReadAllTextAsync(configPath), BytexJson.Options)!;
        foreach ((string title, Variant[] variants) in new[] { ("Controls", Controls), ("Cost per fill", Costs), ("Neighbours", development ? Neighbours : []) })
        {
            if (variants.Length == 0)
            {
                continue;
            }

            Console.WriteLine();
            Console.WriteLine($"| {title}, {window} | Return % | By year % | Max DD % | Sharpe | Legs | Funding | Costs | Fills | Halted |");
            Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|");
            string[] rows = new string[variants.Length];
            await Parallel.ForEachAsync(Enumerable.Range(0, variants.Length), new ParallelOptions { MaxDegreeOfParallelism = 2 }, async (i, ct) =>
            {
                BacktestRunConfig run = Apply(shipped, variants[i], development);
                BacktestResult result = await new BacktestNode(new PluginRegistry()).RunAsync(run, ct);
                rows[i] = result.FaultedStrategies.Count == 0 ? Row(variants[i].Name, result, development) : throw new InvalidOperationException($"{variants[i].Name} faulted.");
            });
            foreach (string row in rows)
            {
                Console.WriteLine(row);
            }
        }

        return 0;
    }

    private static BacktestRunConfig Apply(BacktestRunConfig shipped, Variant variant, bool development)
    {
        JsonNode payload = JsonNode.Parse(shipped.Strategies[0].Payload.GetRawText())!;
        foreach ((string parameter, JsonNode value) in variant.Changes)
        {
            payload[parameter] = value.DeepClone();
        }

        // The type is compiled in here rather than loaded as a plugin; naming it is what loads its assembly.
        BacktestRunConfig run = shipped with
        {
            OutputDirectory = null,
            Strategies = [shipped.Strategies[0] with { Name = typeof(FixedForFloatingStrategy).FullName!, Payload = JsonSerializer.SerializeToElement(payload) }],
        };
        if (variant.ChargedPerFill is { } rate)
        {
            run = run with { Venues = [run.Venues[0] with { Fees = run.Venues[0].Fees! with { Maker = rate, Taker = rate, Note = variant.Name } }] };
        }

        if (!development)
        {
            return run;
        }

        // Development runs end before the holdout starts and mark what is still open, as the full run does there. They
        // must also work on a catalog prepared without the holdout, which lacks the contracts listed later.
        MarketArchive catalog = new(shipped.Data[0].CatalogPath);
        return run with
        {
            End = Curve.Holdout - TimeSpan.FromTicks(1),
            ClosePositionsAtEnd = false,
            Data = [.. shipped.Data.Where(d => catalog.Instrument(d.MarketKey ?? d.CandleSeries!.Value.MarketKey) is not null)],
        };
    }

    private static string Row(string name, BacktestResult result, bool development)
    {
        Curve curve = new Curve(result.Currencies.Single().StartingBalance, result.EquityCurves[Currencies.USDT].Select(p => (p.Timestamp, p.Equity))).Part(development);
        decimal funding = result.Funding.Where(f => f.Timestamp < Curve.Holdout == development).Sum(f => f.Amount);
        List<FillReportRow> fills = [.. result.Fills.Where(f => f.EventTime < Curve.Holdout == development)];
        decimal costs = fills.Sum(f => f.Commission.Amount);
        UnixNanos? halted = result.Positions.Where(p => p.ExitReason == "drawdown").Min(p => p.TsClosed);
        string years = string.Join(", ", curve.Years().Select(year => (year.Return * 100m).ToString("0.0", CultureInfo.InvariantCulture)));
        return string.Create(CultureInfo.InvariantCulture,
            $"| {name} | {curve.Return * 100m:0.00} | {years} | {curve.Drawdown().Share * 100m:0.00} | {curve.Sharpe():0.00} | {curve.End - curve.Start - funding + costs:0} | {funding:0} | {-costs:0} | {fills.Count} | {halted?.ToDateTimeOffset().ToString("yyyy-MM", CultureInfo.InvariantCulture) ?? "no"} |");
    }
}
