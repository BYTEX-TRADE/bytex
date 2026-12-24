using System.Diagnostics;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Validation;
using CascadeGuard;

namespace StressReplay;

public sealed record ReplayRun(BacktestResult Result, IReadOnlyList<EquityPoint> Equity, IReadOnlyList<DateTimeOffset> Trips, TimeSpan Elapsed);

public static class Replay
{
    public const decimal StartingBalance = 100_000m;

    public static NodeCatalog Catalog() => NodeCatalogComposer.Compose([new CascadeGuardPlugin()]);

    public static ReplayRun Run(string json, MarketHistory history, IReadOnlyDictionary<string, decimal>? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        NodeCatalog catalog = Catalog();
        DocumentStrategyConfig config = new()
        {
            Document = GuardWiring.Read(json),
            StrategyId = new StrategyId("Stress-001"),
            ParameterOverrides = overrides,
        };
        ValidationReport report = new DocumentValidator(catalog).Validate(config.Document);
        if (!report.IsValid)
        {
            throw new InvalidOperationException("The document is not valid: " + string.Join("; ", report.Blocks));
        }

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "stress" });
        engine.AddInstrument(history.Instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = history.Instrument.Venue,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(StartingBalance, history.Instrument.SettlementCurrency)],
        });
        engine.AddData(history.Funding.Cast<IData>());
        engine.AddData(history.Bars.Cast<IData>());
        List<DateTimeOffset> trips = [];
        DocumentStrategy strategy = new(config, catalog);
        engine.AddStrategy(strategy);

        Stopwatch clock = Stopwatch.StartNew();
        engine.Run();
        clock.Stop();

        BacktestResult result = engine.GetResult();
        if (result.FaultedStrategies.Count > 0)
        {
            throw new InvalidOperationException("The strategy faulted during the replay, so its figures mean nothing.");
        }

        trips.AddRange(strategy.Decisions.Where(d => d.Kind == "tripped").Select(d => d.EventTime.ToDateTimeOffset()));
        return new ReplayRun(result, result.EquityCurves[history.Instrument.SettlementCurrency], trips, clock.Elapsed);
    }
}
