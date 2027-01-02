using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Examples;

namespace Sireadell.ShuffleTest.Tool;

/// <summary>
/// The Engine's sample generator draws every step on its own, so the order of its moves means nothing. On such data a
/// 5 % test should pass about 5 % of the time. This counts that with the strategy's own rule class, over windows that
/// share no move with each other.
/// </summary>
public static class Calibrate
{
    /// <summary>Windows that rose, and how many of those passed.</summary>
    public readonly record struct Tally(int Windows, int Rising, int Passed)
    {
        public decimal Share => Rising == 0 ? 0m : (decimal)Passed / Rising;

        /// <summary>The first mark, set before any run: between 4 % and 6 %.</summary>
        public bool InBand => Rising > 0 && Share is >= 0.04m and <= 0.06m;
    }

    public static int Run(Dictionary<string, string> options)
    {
        int count = int.Parse(options.GetValueOrDefault("bars", "200000"), CultureInfo.InvariantCulture);
        int generatorSeed = int.Parse(options.GetValueOrDefault("generator-seed", "7"), CultureInfo.InvariantCulture);
        long seed = long.Parse(options.GetValueOrDefault("seed", "20260101"), CultureInfo.InvariantCulture);

        CurrencyPair pair = TestData.BtcUsdt();
        CandleSeries series = new(pair.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        IReadOnlyList<Bar> bars = TestData.RandomWalkBars(pair, series, count, seed: generatorSeed);
        Tally tally = Count(bars, new Settings { Seed = seed });

        double error = tally.Rising == 0 ? 0d : Math.Sqrt(0.05 * 0.95 / tally.Rising);
        Console.WriteLine(Program.Text($"{bars.Count} generated candles, {tally.Windows} windows that share no move, {tally.Rising} of them rose"));
        Console.WriteLine(Program.Text($"{(tally.InBand ? "PASS" : "FAIL")} mark 1, false passes: {tally.Passed} of {tally.Rising} = {100m * tally.Share:0.00} % (4 to 6 % wanted; chance alone moves this by about {100d * error:0.00} points)"));
        return tally.InBand ? 0 : 1;
    }

    public static Tally Count(IReadOnlyList<Bar> bars, Settings settings)
    {
        ArgumentNullException.ThrowIfNull(bars);
        ArgumentNullException.ThrowIfNull(settings);
        int windows = 0;
        int rising = 0;
        int passed = 0;
        for (int last = settings.Window; last < bars.Count; last += settings.Window)
        {
            windows++;
            double[] returns = settings.ReturnsUpTo(bars, last);
            if (returns.Sum() <= 0d)
            {
                continue;
            }

            rising++;
            if (settings.Read(returns, bars[last].EventTime.Value).Passes(settings.PassLevel))
            {
                passed++;
            }
        }

        return new Tally(windows, rising, passed);
    }
}
