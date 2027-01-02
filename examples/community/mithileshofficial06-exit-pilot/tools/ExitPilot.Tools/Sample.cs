using System.CommandLine;

namespace ExitPilot.Tools;

/// <summary>
/// A small data set with made-up prices, made-up validators and a fixed seed. It needs no download and shows every part of the
/// strategy in a few seconds. Its results say nothing about real markets.
/// </summary>
internal static class Sample
{
    private const string Folder = Options.DataFolder + "/sample";
    private const long Minute = 60;
    private const long Hour = 3600;
    private const long Day = 86_400;
    private const int Days = 24;
    private const int Validators = 1_000_000;
    private const int PaidInOneBlock = 16;

    /// <summary>A round of the payout line in the sample.</summary>
    private const long Lap = 8 * Day;

    private static readonly long Start = Configs.Seconds("2030-01-01T00:00:00Z");

    public static Command Command()
    {
        Option<string> folder = new("--out") { Description = "Folder for the sample", DefaultValueFactory = _ => Folder };
        Option<ulong> seed = new("--seed") { Description = "Start value of the random numbers", DefaultValueFactory = _ => 2030UL };
        Command command = new("sample", "Write a small made-up data set with its lists and its configuration. Needs no download.") { folder, seed };
        command.SetAction((parse, ct) => RunAsync(parse.GetValue(folder)!, parse.GetValue(seed), ct));
        return command;
    }

    private static async Task<int> RunAsync(string folder, ulong seed, CancellationToken ct)
    {
        Dice dice = new(seed);
        List<Candle> prices = [.. Prices(dice)];
        List<(long, decimal)> funding = [.. Enumerable.Range(1, (Days * 3) - 1).Select(i => ((Start + (i * 8 * Hour)) * 1000, dice.Next(-5, 16) * 0.00001m))];
        await Catalogs.WriteAsync($"{folder}/catalog", [prices], [prices], funding, ct).ConfigureAwait(false);

        List<ExitEntry> exits = [];
        List<Payment> payments = [];
        for (int owner = 0; owner < 4; owner++)
        {
            long asked = Start + (((owner * 2) + 1) * Day) + (dice.Next(3, 20) * Hour) + dice.Next(1, 3600);
            string day = Lists.Utc(asked)[..10];
            foreach (int validator in Enumerable.Range(0, 6).Select(_ => dice.Next(1, Validators)).Order())
            {
                long unlock = asked + (5 * Day) + dice.Next(0, (int)Day);
                exits.Add(new ExitEntry(day, 0, asked, validator, unlock));
                foreach (long time in Turns(validator).Where(t => t > asked))
                {
                    bool payout = time >= unlock;
                    payments.Add(new Payment(validator, time, time, (payout ? 32m : 0m) + (dice.Next(9_000_000, 20_000_000) / 1_000_000_000m)));
                    if (payout)
                    {
                        break;
                    }
                }
            }
        }

        Lists.WriteExits($"{folder}/exits.csv", exits);
        Lists.WritePayments($"{folder}/payments.csv", payments);
        Lists.WriteLine($"{folder}/payout-line.csv", Line());
        Configs.Write($"{folder}/backtest.json", new Run("sample", $"{folder}/exits.csv", $"{folder}/payments.csv", $"{folder}/payout-line.csv", Start, Start + (Days * Day))
        {
            Catalog = $"{folder}/catalog",
            Wallet = 1_000_000m,
            Cash = 400_000m,
        });
        Console.WriteLine($"{folder}: {prices.Count} candles, {funding.Count} funding rates, {exits.Count} validators of 4 owners, and backtest.json. All of it is made up.");
        return 0;
    }

    /// <summary>A price that wanders, with a fall of a fifth within three hours on the fifth day.</summary>
    private static IEnumerable<Candle> Prices(Dice dice)
    {
        decimal price = 3000m;
        for (int minute = 0; minute < Days * 1440; minute++)
        {
            decimal open = price;
            bool fall = minute is >= (5 * 1440) + 600 and < (5 * 1440) + 780;
            price += Math.Round(price * ((dice.Next(-100, 101) * 0.00001m) - (fall ? 0.0012m : 0m)), 2);
            decimal high = Math.Max(open, price) + (dice.Next(0, 100) * 0.01m);
            decimal low = Math.Min(open, price) - (dice.Next(0, 100) * 0.01m);
            yield return new Candle(Start + (minute * Minute), open, high, low, price, dice.Next(200, 2000));
        }
    }

    // The line pays the numbers evenly, one round in eight days. The readings begin eight rounds before the first exit.
    private static IEnumerable<LineReading> Line()
    {
        for (long time = Start - (8 * Lap); time < Start + (Days * Day); time += 3 * Hour)
        {
            int last = (int)((time - Start + (8 * Lap)) % Lap * Validators / Lap) + 1;
            yield return new LineReading(time, time, Math.Max(1, last - PaidInOneBlock + 1), last);
        }
    }

    private static IEnumerable<long> Turns(int validator)
    {
        long first = Start + (validator * Lap / Validators);
        return Enumerable.Range(0, Days / 8).Select(lap => first + (lap * Lap));
    }

    /// <summary>Random whole numbers (SplitMix64) that are the same on every system and in every version of .NET.</summary>
    private sealed class Dice(ulong seed)
    {
        private ulong _state = seed;

        /// <summary>A number from <paramref name="low"/> to just below <paramref name="high"/>.</summary>
        public int Next(int low, int high)
        {
            _state += 0x9E3779B97F4A7C15UL;
            ulong mixed = (_state ^ (_state >> 30)) * 0xBF58476D1CE4E5B9UL;
            mixed = (mixed ^ (mixed >> 27)) * 0x94D049BB133111EBUL;
            return low + (int)((mixed ^ (mixed >> 31)) % (ulong)(high - low));
        }
    }
}
