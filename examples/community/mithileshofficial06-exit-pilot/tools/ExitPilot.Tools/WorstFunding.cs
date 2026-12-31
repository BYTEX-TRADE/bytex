using System.CommandLine;
using System.Globalization;

namespace ExitPilot.Tools;

/// <summary>
/// The 31 days with the most expensive funding for a short since 2021, from 27 August 2022, before and after the Merge. Nobody could leave
/// Ethereum's staking then, so the validator and its payout are made up. Prices and funding are real.
/// </summary>
internal static class WorstFunding
{
    private const int Validator = 500_000;
    private const long Day = 86_400;
    private const long Lap = 8 * Day;
    private const int Validators = 1_000_000;

    public static Command Command()
    {
        Option<string> data = Options.Data();
        Command command = new("worst-funding", "Protect made-up ETH through the most expensive 31 days of funding since 2021.") { data };
        command.SetAction(parse => Run(parse.GetValue(data)!));
        return command;
    }

    private static void Run(string data)
    {
        long asked = Configs.Seconds("2022-08-27T00:00:35Z");
        long paid = asked + (31 * Day);
        string line = $"{data}/worst-funding-line.csv";
        string payments = $"{data}/worst-funding-payments.csv";

        // A line that pays everybody once in eight days and reaches this validator exactly on the day of its payout.
        Lists.WriteLine(line, Enumerable.Range(0, 100 * 8).Select(i => asked - (70 * Day) + (i * 3 * 3600L)).Select(time =>
        {
            int last = (int)((((time - paid) % Lap) + Lap + (Lap / 2)) % Lap * Validators / Lap) + 1;
            return new LineReading(time, time, Math.Max(1, last - 15), last);
        }));
        Payment payout = new(Validator, 0, paid, Eth: 32m);
        Lists.WritePayments(payments, [payout]);

        Study study = new(data, []);
        decimal cash = study.Cash(asked, 0m, flat: 0.8m).Cash;
        Receipt receipt = study.One([new ExitEntry("2022-08-27", 0, asked, Validator, paid - Day)], payout, payments, line, cash);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Promised {receipt.Promised:N2}, delivered {receipt.Delivered:N2} USDT ({receipt.Percent:+0.00;-0.00}%). Funding {receipt.Funding:N2} USDT, {100m * receipt.Funding / receipt.Promised:+0.00;-0.00}% of the promise. Without protection {100m * ((receipt.WithoutProtection / receipt.Promised) - 1m):+0.0;-0.0}%. Protection {receipt.Protection}."));
    }
}
