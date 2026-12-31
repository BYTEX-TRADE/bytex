using System.CommandLine;
using System.Globalization;

namespace ExitPilot.Tools;

/// <summary>
/// ExitPilot against what somebody could do by hand: take out the first validator of the block without a look at the payout line, send all
/// the cash to one exchange, open an equal short there and leave it alone until the ETH has arrived. On the 100 days of the main run, each
/// validator with its own wallet and the same share of cash. Then once more, and one exchange stops answering in the crash of 10 October 2025.
/// </summary>
internal static class PlainShort
{
    private const string Header = "rule,exchange_fails," + Receipt.Header;

    /// <summary>What the cash guide said on the first day of the main run.</summary>
    private const decimal Share = 0.494m;

    /// <summary>The plain short sends everything at once. This little extra pays for the transfers.</summary>
    private const decimal Fees = 100m;

    public static Command Command()
    {
        Option<string> data = Options.Data();
        Option<string> at = new("--at") { Description = "When the exchange stops answering", DefaultValueFactory = _ => "2025-10-10T21:21:00Z" };
        Option<string> file = new("--out") { Description = "File for the results", DefaultValueFactory = _ => "reports/plain-short.csv" };
        Command command = new("plain", "Compare ExitPilot with a plain short on one exchange. Needs the download set main.") { data, at, file };
        command.SetAction((parse, ct) => Task.FromResult(Run(parse.GetValue(data)!, Configs.Seconds(parse.GetValue(at)!), parse.GetValue(file)!, ct)));
        return command;
    }

    private static int Run(string data, long at, string file, CancellationToken ct)
    {
        Study study = new(data, [], mainOnly: true);
        string line = Options.List("payout-line.csv");
        IReadOnlyList<LineReading> readings = Lists.ReadLine(line);
        PayoutLine real = new(readings, long.MaxValue);
        List<string> rows = [];
        string payments = Path.Combine(Path.GetTempPath(), $"plain-short-{Guid.NewGuid():N}.csv");
        try
        {
            foreach (long? fails in new long?[] { null, at })
            {
                foreach (bool plain in new[] { false, true })
                {
                    List<Receipt> receipts = [];
                    foreach (IGrouping<string, ExitEntry> day in Lists.ReadExits(Options.List("exits.csv")).GroupBy(e => e.Day))
                    {
                        ct.ThrowIfCancellationRequested();
                        int chosen = plain ? day.First().Validator : new PayoutLine(readings, day.First().Asked).Choose([.. day.Select(e => (e.Validator, e.Unlock))]).Validator;
                        ExitEntry exit = day.Single(e => e.Validator == chosen);
                        Payment payout = new(chosen, 0, (long)real.Passes(chosen).First(p => p >= exit.Unlock), 32m);
                        if (fails is { } time && (exit.Asked >= time || payout.Time <= time))
                        {
                            // Only the validators that were waiting at that moment.
                            continue;
                        }

                        Lists.WritePayments(payments, [payout]);
                        decimal cash = study.Cash(exit.Asked, 0m, Share).Cash + Fees;
                        Receipt receipt = study.One([exit], payout, payments, line, cash, plain ? Share : null, fails);
                        receipts.Add(receipt);
                        rows.Add($"{(plain ? "plain short" : "ExitPilot")},{(fails is null ? "no" : "yes")},{receipt.ToCsv()}");
                    }

                    Show(plain, fails, receipts);
                }
            }
        }
        finally
        {
            File.Delete(payments);
        }

        Lists.Write(file, Header, rows);
        Console.WriteLine($"Written to {file}.");
        return 0;
    }

    private static void Show(bool plain, long? fails, List<Receipt> receipts)
    {
        decimal promised = receipts.Sum(r => r.Promised);
        decimal lost = receipts.Sum(r => r.Lost);
        double wait = receipts.Average(r => (r.Paid!.Value - r.Asked) / 86_400.0);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{(plain ? "Plain short" : "ExitPilot"),-12}{(fails is null ? "all exchanges work" : "an exchange fails"),-20}{receipts.Count(r => Math.Abs(r.Percent) <= 1m)} of {receipts.Count} within 1%, {receipts.Min(r => r.Percent):+0.0;-0.0}% to {receipts.Max(r => r.Percent):+0.0;-0.0}%, {receipts.Count(r => r.Protection == Receipt.Kept)} protected to the end, average wait {wait:0.0} days, lost {lost:N0} USDT ({100m * lost / promised:0.0}%)"));
    }
}
