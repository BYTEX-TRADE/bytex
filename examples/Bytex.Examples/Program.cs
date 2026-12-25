using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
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
            case "backtest-atr-vwap":
                return BacktestAtrVwap(args.Skip(1).ToArray());
            case "write-sample-catalog":
                return WriteSampleCatalog(args.Skip(1).ToArray());
            default:
                Console.WriteLine("Unknown example. Available: backtest-ema-cross, write-sample-catalog <path> [bars]");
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

    private static int BacktestAtrVwap(string[] args)
    {
        int bars = args.Length > 0 ? int.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture) : 20_000;
        using ILoggerFactory loggerFactory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Warning).AddSimpleConsole(o => o.SingleLine = true));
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
        string csv = Environment.GetEnvironmentVariable("BYTEX_CSV") ?? "";
        if (csv.Length > 0)
        {
            List<Bar> realBars = [];
            foreach (string line in File.ReadLines(csv).Skip(1))
            {
                string[] f = line.Split(',');
                UnixNanos ts = UnixNanos.FromDateTimeOffset(DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(f[0], System.Globalization.CultureInfo.InvariantCulture)));
                realBars.Add(new Bar(candleSeries, instrument.MakePrice(decimal.Parse(f[1], System.Globalization.CultureInfo.InvariantCulture)), instrument.MakePrice(decimal.Parse(f[2], System.Globalization.CultureInfo.InvariantCulture)), instrument.MakePrice(decimal.Parse(f[3], System.Globalization.CultureInfo.InvariantCulture)), instrument.MakePrice(decimal.Parse(f[4], System.Globalization.CultureInfo.InvariantCulture)), instrument.MakeQuantity(decimal.Parse(f[5], System.Globalization.CultureInfo.InvariantCulture)), ts, ts));
            }
            engine.AddData(realBars.Cast<IData>());
        }
        else
        {
            engine.AddData(TestData.RandomWalkBars(instrument, candleSeries, bars).Cast<IData>());
        }
        engine.AddStrategy(new AtrVwapReversion(new AtrVwapReversionConfig
        {
            StrategyId = new StrategyId("AtrVwap-001"),
            MarketKey = instrument.Id,
            CandleSeries = candleSeries,
            TradeSize = 0.1m,
            DeviationMultiple = decimal.Parse(Environment.GetEnvironmentVariable("DEV") ?? "2", System.Globalization.CultureInfo.InvariantCulture),
            VolumeMultiple = decimal.Parse(Environment.GetEnvironmentVariable("VOL") ?? "3", System.Globalization.CultureInfo.InvariantCulture),
        }));
        engine.Run();
        Console.WriteLine(engine.GetResult().Summary());
        return 0;
    }
}
