using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Examples.Oracle;
using Bytex.Examples.Strategies;
using Microsoft.Extensions.Logging;

namespace Bytex.Examples;

internal static class Program
{
    private static int Main(string[] args)
    {
        string example = args.Length > 0 ? args[0] : "backtest-ema-cross";
        switch (example)
        {
            case "backtest-ema-cross":
                return BacktestEmaCross(args.Skip(1).ToArray());
            case "backtest-oracle":
                return BacktestOracle(args.Skip(1).ToArray());
            case "write-sample-catalog":
                return WriteSampleCatalog(args.Skip(1).ToArray());
            default:
                Console.WriteLine("Unknown example. Available: backtest-ema-cross [bars], backtest-oracle [bars], write-sample-catalog <path> [bars]");
                return 1;
        }
    }

    /// <summary>
    /// Writes the sample instrument and synthetic minute bars into a catalog so the CLI can run a backtest from configuration.
    /// </summary>
    private static int WriteSampleCatalog(string[] args)
    {
        string path = args.Length > 0 ? args[0] : "catalog";
        int bars = args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 5_000;
        Instrument instrument = TestData.BtcUsdt();
        CandleSeries candleSeries = new(instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        Bytex.Data.MarketArchive catalog = new(path);
        catalog.WriteInstrumentsAsync([instrument]).GetAwaiter().GetResult();
        catalog.WriteBarsAsync(TestData.RandomWalkBars(instrument, candleSeries, bars)).GetAwaiter().GetResult();
        Console.WriteLine($"Wrote {instrument.Id} and {bars} bars of {candleSeries} to {catalog.RootPath}");
        return 0;
    }

    private static int BacktestEmaCross(string[] args)
    {
        int bars = args.Length > 0 ? int.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture) : 5_000;
        using ILoggerFactory loggerFactory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Information).AddSimpleConsole(o => o.SingleLine = true));

        Instrument instrument = TestData.BtcUsdt();
        CandleSeries candleSeries = new(instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));

        using BacktestEngine engine = new(new BacktestEngineConfig(), loggerFactory);
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestData.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(TestData.RandomWalkBars(instrument, candleSeries, bars).Cast<IData>());
        engine.AddStrategy(new EmaCross(new EmaCrossConfig
        {
            StrategyId = new StrategyId("EmaCross-001"),
            MarketKey = instrument.Id,
            CandleSeries = candleSeries,
            FastPeriod = 10,
            SlowPeriod = 30,
            TradeSize = 0.5m,
        }));

        engine.Run();
        BacktestResult result = engine.GetResult();
        Console.WriteLine();
        Console.WriteLine(result.Summary());
        return 0;
    }

    private static int BacktestOracle(string[] args)
    {
        if (args.Length > 1 ||
            (args.Length == 1 && (!int.TryParse(args[0], System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int parsedBars) || parsedBars < 1)))
        {
            Console.Error.WriteLine("Usage: backtest-oracle [positive-bar-count]");
            return 1;
        }

        int bars = args.Length == 0 ? 5_000 : int.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture);
        Instrument instrument = TestData.BtcUsdt();
        CandleSeries candleSeries = new(instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        Bar[] sharedBars = [.. TestData.RandomWalkBars(instrument, candleSeries, bars)];

        using BacktestEngine oracleEngine = CreateBacktestEngine(instrument, sharedBars);
        OracleStrategy oracle = new(new OracleConfig
        {
            StrategyId = new StrategyId("Oracle-001"),
            MarketKey = instrument.Id,
            CandleSeries = candleSeries,
        });
        oracleEngine.AddStrategy(oracle);
        oracleEngine.Run();
        BacktestResult oracleResult = oracleEngine.GetResult();

        using BacktestEngine baselineEngine = CreateBacktestEngine(instrument, sharedBars);
        baselineEngine.AddStrategy(new EmaCross(new EmaCrossConfig
        {
            StrategyId = new StrategyId("EmaCross-Baseline"),
            MarketKey = instrument.Id,
            CandleSeries = candleSeries,
            FastPeriod = 10,
            SlowPeriod = 30,
            TradeSize = 0.02m,
        }));
        baselineEngine.Run();
        BacktestResult baselineResult = baselineEngine.GetResult();

        OraclePerformanceSummary performance = OracleAnalytics.Summarize(oracle.ClosedTrades);
        Console.WriteLine($"ORACLE ({bars} shared synthetic minute bars)");
        Console.WriteLine(oracleResult.Summary());
        PrintUsdtPnl("ORACLE", oracleResult);
        Console.WriteLine($"Retained decisions: {oracle.Decisions.Count}; retained closed trades: {performance.Trades}; " +
            $"wins: {performance.Winners}; losses: {performance.Losers}; " +
            $"win rate: {performance.WinRatePercent:F2}%; retained realized P&L (settlement-currency fees included): {performance.RealizedPnl:F2}; " +
            $"retained profit factor: {performance.ProfitFactor?.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) ?? "n/a"}");
        Console.WriteLine("Retained no-trade decisions by regime: " +
            string.Join(", ", oracle.RejectionsByRegime.Select(x => $"{x.Key}={x.Value}")));
        Console.WriteLine("Retained no-trade decisions by reason: " +
            string.Join(", ", oracle.RejectionsByReason.Select(x => $"{x.Key}={x.Value}")));
        if (oracle.Decisions.LastOrDefault(d => d.Action == OracleAction.NoTrade) is { } sampleRejection)
        {
            Console.WriteLine($"Recent no-trade example: {sampleRejection.Regime}, {sampleRejection.Direction}; " +
                $"reasons: {string.Join(", ", sampleRejection.RejectionReasons)}; {sampleRejection.Rationale}");
        }
        Console.WriteLine();
        Console.WriteLine("EMA cross baseline (same bars, starting balances, venue, and instrument fees)");
        Console.WriteLine(baselineResult.Summary());
        PrintUsdtPnl("EMA cross baseline", baselineResult);
        return 0;
    }

    private static void PrintUsdtPnl(string label, BacktestResult result)
    {
        CurrencyStatistics usdt = result.Currencies.Single(c => c.Currency.Equals(Currencies.USDT));
        decimal grossPricePnl = usdt.RealizedPnl + usdt.TotalCommissions;
        Console.WriteLine(
            $"{label} USDT price P&L before commissions (net realized + commissions): {grossPricePnl:F8}; " +
            $"net realized P&L after settlement-currency commissions: {usdt.RealizedPnl:F8}; " +
            $"USDT commissions: {usdt.TotalCommissions:F8}; " +
            $"net closed trades: {result.Trades.ClosedPositions} " +
            $"(wins {result.Trades.Winners}, losses {result.Trades.Losers}, breakeven {result.Trades.Breakeven}); " +
            $"average winner: {result.Trades.AverageWinner:F8}, average loser: {result.Trades.AverageLoser:F8}");
    }

    private static BacktestEngine CreateBacktestEngine(Instrument instrument, IReadOnlyList<Bar> bars)
    {
        BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = instrument.Venue,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(bars.Cast<IData>());
        return engine;
    }
}
