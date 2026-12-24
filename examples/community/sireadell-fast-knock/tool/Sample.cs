using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Sireadell.FastKnock.Tool;

/// <summary>Made-up candles for the four markets, to try the whole chain without any market data. They mean nothing.</summary>
internal static class Sample
{
    private static readonly (string Symbol, double Price)[] Markets = [("BTCUSDT", 40_000), ("ETHUSDT", 2_500), ("LTCUSDT", 100), ("XRPUSDT", 0.6)];

    public static int Run(Dictionary<string, string> options)
    {
        int days = int.Parse(options.GetValueOrDefault("days", "400"), CultureInfo.InvariantCulture);
        int seed = int.Parse(options.GetValueOrDefault("seed", "1"), CultureInfo.InvariantCulture);
        MarketArchive catalog = new(Program.Need(options, "catalog"));
        Random random = new(seed);
        long start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        foreach ((string symbol, double first) in Markets)
        {
            Instrument pair = Binance.Pair(symbol);
            CandleSeries series = Binance.Series(pair.Id);
            List<Bar> bars = [];
            double price = first;
            double burst = 1;
            for (int i = 1; i <= days * 96; i++)
            {
                // Movement comes in bursts, as it does in markets, but without any trend.
                burst = Math.Clamp(burst * Math.Exp(0.05 * Normal(random)) * Math.Pow(burst, -0.01), 0.3, 6);
                double open = price;
                double close = open * Math.Exp(0.003 * burst * Normal(random));
                double wick = 0.001 * burst;
                double high = Math.Max(open, close) * (1 + (wick * random.NextDouble()));
                double low = Math.Min(open, close) * (1 - (wick * random.NextDouble()));
                UnixNanos at = new(start + (i * 900_000_000_000L));
                Price p(double v) => pair.MakePrice((decimal)v);
                bars.Add(new Bar(series, p(open), p(high), p(low), p(close), pair.MakeQuantity((decimal)(2_000_000 / open)), at, at));
                price = close;
            }

            catalog.WriteInstrumentsAsync([pair]).GetAwaiter().GetResult();
            catalog.WriteBarsAsync(bars).GetAwaiter().GetResult();
        }

        Console.WriteLine($"made-up candles for four markets written to {catalog.RootPath}");
        return 0;
    }

    private static double Normal(Random random) => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
}
