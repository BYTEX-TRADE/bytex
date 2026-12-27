using System.Globalization;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Sireadell.PaidToWait.Tool;

/// <summary>
/// Made-up candles for BTC and ETH and their quarterly futures, so the package runs without a network connection. Prices
/// drift up and down for months at a time, and each future's premium shrinks to nothing by its delivery. The data says
/// nothing about markets.
/// </summary>
public static class Sample
{
    /// <summary>1 January 2020, 00:00 UTC.</summary>
    public static readonly DateOnly Start = new(2020, 1, 1);

    public static int Run(Dictionary<string, string> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        int days = Program.Whole(options, "days", "900");
        MarketArchive catalog = Markets.NewCatalog(Program.Need(options, "catalog"));
        List<Instrument> instruments = [];
        foreach (string code in Markets.Main)
        {
            instruments.Add(Markets.Spot(code));
            instruments.AddRange(Futures(code, days));
        }

        catalog.WriteInstrumentsAsync(instruments).GetAwaiter().GetResult();
        foreach (IGrouping<object, Bar> market in Data(days, Program.Whole(options, "seed", "1")).GroupBy(b => (object)b.CandleSeries.MarketKey))
        {
            catalog.WriteBarsAsync([.. market]).GetAwaiter().GetResult();
        }

        Console.WriteLine($"{days} made-up days of {string.Join(" and ", Markets.Main)} with {instruments.Count - Markets.Main.Length} futures written to {catalog.RootPath}");
        return 0;
    }

    public static CryptoFuture[] Futures(string code, int days) => [.. Markets.Deliveries(Start, Start.AddDays(days + 200)).Where(d => Markets.DeliveryTime(d) - (190L * Markets.Day) < Markets.At(Start) + (days * Markets.Day)).Select(d => Markets.Future(code, d))];

    /// <summary>All candles in time order.</summary>
    public static IEnumerable<Bar> Data(int days, int seed)
    {
        Random random = new(seed);
        long start = Markets.At(Start);
        double[] price = [40_000, 2_000];
        double drift = 0.0002;
        CryptoFuture[][] futures = [.. Markets.Main.Select(code => Futures(code, days))];
        double[][] premium = [.. futures.Select(f => f.Select(_ => 0.02 + (0.10 * random.NextDouble())).ToArray())];
        CurrencyPair[] spot = [.. Markets.Main.Select(Markets.Spot)];
        for (int hour = 1; hour <= days * 24; hour++)
        {
            long at = start + (hour * Markets.Hour);
            if (random.NextDouble() < 1.0 / (70 * 24))
            {
                drift = (random.NextDouble() - 0.5) * 0.0010;
            }

            double shared = random.NextDouble() - 0.5;
            for (int i = 0; i < price.Length; i++)
            {
                double open = price[i];
                price[i] = open * (1 + drift + (0.012 * shared) + (0.006 * (random.NextDouble() - 0.5)));
                yield return Candle(spot[i], at, (decimal)open, (decimal)price[i]);
                for (int f = 0; f < futures[i].Length; f++)
                {
                    long left = futures[i][f].Expiration.Value - at;
                    if (left < 0 || left > 190L * Markets.Day)
                    {
                        continue;
                    }

                    double over = 1 + (premium[i][f] * left / (365.0 * Markets.Day));
                    yield return Candle(futures[i][f], at, (decimal)(open * over), (decimal)(price[i] * over));
                }
            }
        }
    }

    public static Bar Candle(Instrument instrument, long at, decimal open, decimal close, decimal volume = 1_000_000m)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        return new Bar(Markets.Series(instrument.Id), instrument.MakePrice(open), instrument.MakePrice(Math.Max(open, close)), instrument.MakePrice(Math.Min(open, close)),
            instrument.MakePrice(close), instrument.MakeQuantity(volume), new UnixNanos(at), new UnixNanos(at));
    }
}
