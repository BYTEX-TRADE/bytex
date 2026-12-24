using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Sireadell.PokerRegret.Tool;

/// <summary>
/// Made-up hourly candles for the two coins, so the package runs without a network connection. They share part of their
/// moves, as the real coins do. They say nothing about markets.
/// </summary>
public static class Sample
{
    public const long HourNanos = 3_600_000_000_000L;

    /// <summary>1 January 2020, 00:00 UTC.</summary>
    public const long Start = 1_577_836_800_000_000_000L;

    public static int Run(Dictionary<string, string> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        int days = int.Parse(options.GetValueOrDefault("days", "700"), CultureInfo.InvariantCulture);
        int seed = int.Parse(options.GetValueOrDefault("seed", "1"), CultureInfo.InvariantCulture);
        MarketArchive catalog = new(Program.Need(options, "catalog"));
        CurrencyPair btc = Binance.Pair("BTCUSDT");
        CurrencyPair eth = Binance.Pair("ETHUSDT");
        (IReadOnlyList<Bar> first, IReadOnlyList<Bar> second) = Candles(days, seed);
        catalog.WriteInstrumentsAsync([btc, eth]).GetAwaiter().GetResult();
        catalog.WriteBarsAsync(first).GetAwaiter().GetResult();
        catalog.WriteBarsAsync(second).GetAwaiter().GetResult();
        Console.WriteLine($"{days} made-up days of {btc.Id} and {eth.Id} written to {catalog.RootPath}");
        return 0;
    }

    public static CandleSeries Series(Instrument instrument)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        return new CandleSeries(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
    }

    public static (IReadOnlyList<Bar> Btc, IReadOnlyList<Bar> Eth) Candles(int days, int seed)
    {
        Random random = new(seed);
        CurrencyPair[] pair = [Binance.Pair("BTCUSDT"), Binance.Pair("ETHUSDT")];
        List<Bar>[] bars = [[], []];
        double[] price = [40_000, 2_000];
        double slope = 0;
        for (int hour = 0; hour < days * 24; hour++)
        {
            // A slope that lasts 60 days on average gives the rule something to follow, and to follow too late.
            if (hour == 0 || random.NextDouble() < 1.0 / (60 * 24))
            {
                slope = (random.NextDouble() - 0.5) * 0.0010;
            }

            double shared = random.NextDouble() - 0.5;
            UnixNanos at = new(Start + ((hour + 1) * HourNanos));
            for (int coin = 0; coin < 2; coin++)
            {
                double open = price[coin];
                double close = open * (1 + slope + (0.018 * shared) + (0.014 * (random.NextDouble() - 0.5)));
                double high = Math.Max(open, close) * (1 + (0.003 * random.NextDouble()));
                double low = Math.Min(open, close) * (1 - (0.003 * random.NextDouble()));
                price[coin] = close;
                CurrencyPair p = pair[coin];
                Price Round(double v) => p.MakePrice((decimal)v);
                bars[coin].Add(new Bar(Series(p), Round(open), Round(high), Round(low), Round(close), p.MakeQuantity(1_000_000m), at, at));
            }
        }

        return (bars[0], bars[1]);
    }
}
