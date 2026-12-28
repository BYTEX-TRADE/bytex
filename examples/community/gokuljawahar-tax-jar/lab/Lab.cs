using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Data;

namespace TaxJar.Lab;

/// <summary>What one run came to. Money is after every sale's tax unless it says "before".</summary>
internal sealed record Outcome(
    decimal Start, decimal EndBeforeTax, decimal Tax, decimal WorstFallBefore, decimal WorstFallAfter,
    int Trades, int Winners, IReadOnlyList<TaxYear> Years, int CappedFills, IReadOnlyList<PauseWindow> JarPauses, TimeSpan TimeHeld)
{
    public decimal EndAfterTax => EndBeforeTax - Tax;

    public decimal TimesBefore => EndBeforeTax / Start;

    public decimal TimesAfter => EndAfterTax / Start;
}

internal sealed record Market(CandleSeries Series, Instrument Instrument, IReadOnlyList<Bar> Candles)
{
    public static async Task<Market> LoadAsync(MarketArchive archive, string coin)
    {
        CandleSeries series = Lab.Series(coin);
        Instrument instrument = archive.Instrument(series.MarketKey)
            ?? throw new InvalidOperationException($"{coin} is not in the catalog.");
        IReadOnlyList<Bar> candles = await archive.BarsAsync(series).ConfigureAwait(false);
        return candles.Count > 0 ? new Market(series, instrument, candles) : throw new InvalidOperationException($"{coin} has no candles in the catalog.");
    }
}

/// <summary>
/// Runs the strategy through the engine from a catalog, then works the tax out again from the engine's own list of
/// closed positions, so the strategy's jar is checked rather than trusted.
/// </summary>
internal static class Lab
{
    public const decimal StartCash = 10_000m;

    public static CandleSeries Series(string coin) => CandleSeries.Parse($"bx-candle:v2/BINANCE/{coin}USDT/hour/4/last/provider");

    public static async Task<Outcome> RunAsync(string catalog, TaxJarConfig config, decimal oneTickSlip = 0m, decimal startCash = StartCash)
    {
        BacktestRunConfig run = new()
        {
            Venues =
            [
                new BacktestVenueConfig
                {
                    Venue = "BINANCE",
                    StartingBalances = [new Money(startCash, Currencies.USDT).ToString()],
                    ProbSlippage = oneTickSlip,
                },
            ],
            Data = [.. config.CandleSeries.Select(s => new BacktestDataConfig { CatalogPath = catalog, DataKind = "bars", CandleSeries = s })],
            Strategies =
            [
                new StrategyDefinition(ImportableStrategyProvider.ProviderId, typeof(TaxJarStrategy).AssemblyQualifiedName!,
                    JsonSerializer.SerializeToElement(config, BytexJson.Strict)),
            ],
        };
        BacktestResult result = await new BacktestNode().RunAsync(run).ConfigureAwait(false);
        if (result.FaultedStrategies.Count > 0)
        {
            throw new InvalidOperationException("The strategy faulted, so there is no result.");
        }

        return Measure(result, config, startCash);
    }

    /// <summary>The same run with the candles already in memory, for tests that need thousands of runs.</summary>
    public static Outcome Run(IReadOnlyList<Market> markets, TaxJarConfig config)
    {
        using BacktestEngine engine = new();
        foreach (Market market in markets)
        {
            engine.AddInstrument(market.Instrument);
        }

        engine.AddVenue(new SimulatedVenueConfig { Venue = markets[0].Instrument.Id.Venue, StartingBalances = [new Money(StartCash, Currencies.USDT)] });
        foreach (Market market in markets)
        {
            engine.AddData(market.Candles.Cast<IData>());
        }

        engine.AddStrategy(new TaxJarStrategy(config));
        engine.Run();
        BacktestResult result = engine.GetResult();
        return result.FaultedStrategies.Count == 0
            ? Measure(result, config, StartCash)
            : throw new InvalidOperationException("The strategy faulted, so there is no result.");
    }

    public static Outcome Measure(BacktestResult result, TaxJarConfig config, decimal startCash)
    {
        if (result.Positions.Any(p => p.TsClosed is null))
        {
            throw new InvalidOperationException("A position is still open, so its tax is unknown.");
        }

        TaxLedger ledger = new(config.Tax);
        Queue<PositionReportRow> sales = new(result.Positions.OrderBy(p => p.TsClosed!.Value));
        List<PauseWindow> pauses = [];
        DateTimeOffset? pausedSince = null;
        decimal peakBefore = startCash, peakAfter = startCash, fallBefore = 0m, fallAfter = 0m, equity = startCash;
        foreach (EquityPoint point in result.EquityCurves[Currencies.USDT])
        {
            while (sales.TryPeek(out PositionReportRow? sale) && sale.TsClosed!.Value <= point.Timestamp)
            {
                sales.Dequeue();
                decimal gain = config.IgnoreFeesInGain
                    ? (sale.AvgPxClose!.Value - sale.AvgPxOpen) * sale.PeakQuantity.Value
                    : sale.RealizedPnl.Amount;
                ledger.RecordSale(sale.TsClosed.Value.ToDateTimeOffset(), gain);
            }

            DateTimeOffset now = point.Timestamp.ToDateTimeOffset();
            ledger.AdvanceTo(now);
            if (ledger.TaxExceedsProfit)
            {
                pausedSince ??= now;
            }
            else if (pausedSince is { } since)
            {
                pauses.Add(new PauseWindow(since, now));
                pausedSince = null;
            }

            equity = point.Equity;
            decimal after = equity - ledger.TotalTax;
            peakBefore = Math.Max(peakBefore, equity);
            peakAfter = Math.Max(peakAfter, after);
            fallBefore = Math.Max(fallBefore, (peakBefore - equity) / peakBefore);
            fallAfter = Math.Max(fallAfter, (peakAfter - after) / peakAfter);
        }

        if (sales.Count > 0)
        {
            throw new InvalidOperationException("A sale happened after the last equity point.");
        }

        if (pausedSince is { } open)
        {
            pauses.Add(new PauseWindow(open, config.SellEverythingAt ?? result.BacktestEnd!.Value.ToDateTimeOffset()));
        }

        IReadOnlyList<TaxYear> years = [.. ledger.FinishedYears, new TaxYear(ledger.Year ?? 0, ledger.YearProfit, ledger.Jar)];
        return new Outcome(startCash, equity, ledger.TotalTax, fallBefore, fallAfter, result.Trades.ClosedPositions,
            result.Trades.Winners, years, result.Participation.BoundedFills, pauses,
            result.Positions.Aggregate(TimeSpan.Zero, (sum, p) => sum + p.Duration!.Value));
    }
}
