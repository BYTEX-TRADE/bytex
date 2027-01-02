using System.Globalization;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Sireadell.ThreeTimesHindsight.Tool;

/// <summary>
/// Made-up candles and funding for BTC and ETH, so the package runs without a network connection. Funding has long
/// spells above and below zero. The data says nothing about markets.
/// </summary>
public static class Sample
{
    public const long Hour = 3_600_000_000_000L;

    /// <summary>1 January 2020, 00:00 UTC.</summary>
    public const long Start = 1_577_836_800_000_000_000L;

    public static readonly string[] Codes = ["BTC", "ETH"];

    public static int Run(Dictionary<string, string> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        int days = int.Parse(options.GetValueOrDefault("days", "400"), CultureInfo.InvariantCulture);
        MarketArchive catalog = new(Program.Need(options, "catalog"));
        foreach (IGrouping<Type, IData> kind in Data(days, int.Parse(options.GetValueOrDefault("seed", "1"), CultureInfo.InvariantCulture)).GroupBy(d => d.GetType()))
        {
            foreach (IGrouping<object, IData> market in kind.GroupBy(d => (object)d.MarketKey!))
            {
                if (kind.Key == typeof(Bar))
                {
                    catalog.WriteBarsAsync([.. market.Cast<Bar>()]).GetAwaiter().GetResult();
                }
                else
                {
                    catalog.WriteFundingRatesAsync([.. market.Cast<FundingRateUpdate>()]).GetAwaiter().GetResult();
                }
            }
        }

        catalog.WriteInstrumentsAsync([.. Codes.SelectMany(c => new Instrument[] { Coins.Spot(c), Coins.Perp(c) })]).GetAwaiter().GetResult();
        Console.WriteLine($"{days} made-up days of {string.Join(" and ", Codes)} written to {catalog.RootPath}");
        return 0;
    }

    /// <summary>Everything in time order, a payment before the candles that end with it.</summary>
    public static IEnumerable<IData> Data(int days, int seed)
    {
        Random random = new(seed);
        double[] price = [40_000, 2_000];
        double[] level = [0.0001, 0.0001];
        for (int hour = 1; hour <= days * 24; hour++)
        {
            long at = Start + (hour * Hour);
            double shared = random.NextDouble() - 0.5;
            for (int i = 0; i < 2; i++)
            {
                if (random.NextDouble() < 1.0 / (20 * 24))
                {
                    level[i] = (random.NextDouble() - 0.35) * 0.0006;
                }

                if (hour % 8 == 0)
                {
                    decimal rate = Math.Round((decimal)(level[i] + ((random.NextDouble() - 0.5) * 0.0002)), 8);
                    yield return new FundingRateUpdate(Coins.PerpKey(Codes[i]), rate, null, new UnixNanos(at), new UnixNanos(at));
                }
            }

            for (int i = 0; i < 2; i++)
            {
                double open = price[i];
                price[i] = open * (1 + (0.012 * shared) + (0.008 * (random.NextDouble() - 0.5)));
                yield return Candle(Coins.Spot(Codes[i]), at, (decimal)open, (decimal)price[i]);
                yield return Candle(Coins.Perp(Codes[i]), at, (decimal)open, (decimal)(price[i] * (1 + (0.0004 * (random.NextDouble() - 0.5)))));
            }
        }
    }

    public static Bar Candle(Instrument instrument, long at, decimal open, decimal close, decimal volume = 1_000_000m)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        return new Bar(Coins.Series(instrument.Id), instrument.MakePrice(open), instrument.MakePrice(Math.Max(open, close)), instrument.MakePrice(Math.Min(open, close)),
            instrument.MakePrice(close), instrument.MakeQuantity(volume), new UnixNanos(at), new UnixNanos(at));
    }
}
