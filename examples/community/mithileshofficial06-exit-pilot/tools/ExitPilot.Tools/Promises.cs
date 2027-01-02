using System.CommandLine;
using System.Globalization;

namespace ExitPilot.Tools;

/// <summary>
/// Twelve promises for validators that asked to leave in December 2026. On 31 December, when they were written down, the ETH of none of them had unlocked.
/// Without payments the command shows the promises. With payments it finishes them in Bytex and writes the receipts.
/// </summary>
internal static class Promises
{
    private const string Header = "day,validator,asked_utc,promised_price,promised,cash,unlock_utc,expected_utc,margin_days";
    private const decimal Eth = 32m;
    private const double Day = 86_400;

    public static Command Command()
    {
        Option<string> exits = new("--exits") { Description = "The validators of each owner", DefaultValueFactory = _ => Options.List("exits-open.csv") };
        Option<string?> payments = new("--payments") { Description = "List of payments, from 'chain payments'. Finishes the promises" };
        Option<string> line = new("--line") { Description = "Readings of the payout line", DefaultValueFactory = _ => Options.List("payout-line.csv") };
        Option<string> data = Options.Data();
        Option<string> file = new("--out") { Description = "File for the results", DefaultValueFactory = _ => "reports/open-promises.csv" };
        Command command = new("promises", "Show the twelve open promises, or finish them with the payments that have arrived.") { exits, payments, line, data, file };
        command.SetAction((parse, ct) => RunAsync(parse.GetValue(exits)!, parse.GetValue(payments), parse.GetValue(line)!, parse.GetValue(data)!, parse.GetValue(file)!, ct));
        return command;
    }

    private static async Task<int> RunAsync(string exits, string? payments, string line, string data, string file, CancellationToken ct)
    {
        List<IGrouping<string, ExitEntry>> owners = [.. Lists.ReadExits(exits).GroupBy(e => e.Day)];
        Dictionary<int, Payment> paid = payments is null ? [] : Lists.ReadPayments(payments).Where(p => p.Eth >= Eth / 2m).ToDictionary(p => p.Validator);
        long last = paid.Count == 0 ? owners[^1].First().Asked : paid.Values.Max(p => p.Time);
        Study study = new(data, await Downloads.NewerAsync(data, Files(owners[0].First().Asked, last), ct).ConfigureAwait(false));
        IReadOnlyList<LineReading> readings = Lists.ReadLine(line);
        List<string> rows = [];
        foreach (IGrouping<string, ExitEntry> owner in owners)
        {
            List<ExitEntry> own = [.. owner];
            long asked = own[0].Asked;
            Pick pick = new PayoutLine(readings, asked).Choose([.. own.Select(e => (e.Validator, e.Unlock))]);
            decimal price = study.PriceBefore(asked);
            decimal cash = study.Cash(asked, ((decimal)((pick.Unlock - asked) / Day)) - Guide.UnlockDays).Cash;
            if (paid.TryGetValue(pick.Validator, out Payment? payout))
            {
                Receipt receipt = study.One(own, payout, payments!, line, cash);
                rows.Add(receipt.ToCsv());
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{owner.Key}: validator {pick.Validator}, promised {receipt.Promised:N2}, delivered {receipt.Delivered:N2} USDT ({receipt.Percent:+0.00;-0.00}%), paid {Lists.Utc(payout.Time)}, protection {receipt.Protection}."));
            }
            else if (payments is null)
            {
                int margin = PayoutLine.Margin(asked, pick.Unlock);
                rows.Add(string.Create(CultureInfo.InvariantCulture, $"{owner.Key},{pick.Validator},{Lists.Utc(asked)},{price},{Eth * price},{cash},{Lists.Utc(pick.Unlock)},{Lists.Utc(pick.Expected)},{margin}"));
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{owner.Key}: validator {pick.Validator}, 32 ETH at {price:0.00} = {Eth * price:N2} USDT, expected {Lists.Utc(pick.Expected)} UTC, give or take {margin} days."));
            }
            else
            {
                Console.WriteLine($"{owner.Key}: validator {pick.Validator} has not been paid yet.");
            }
        }

        Lists.Write(file, payments is null ? Header : Receipt.Header, rows);
        Console.WriteLine($"Written to {file}.");
        return 0;
    }

    // Daily price files from the first exit to the end, and the funding of each month. Binance publishes the funding when a month is over.
    private static IEnumerable<(string File, string Address)> Files(long from, long to)
    {
        DateTime first = DateTimeOffset.FromUnixTimeSeconds(from).UtcDateTime.Date.AddDays(-1);
        DateTime last = DateTimeOffset.FromUnixTimeSeconds(to).UtcDateTime.Date;
        for (DateTime day = first; day <= last; day = day.AddDays(1))
        {
            string date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            yield return ($"minute/spot-{date}.zip", $"spot/daily/klines/ETHUSDT/1m/ETHUSDT-1m-{date}.zip");
            yield return ($"minute/perp-{date}.zip", $"futures/um/daily/klines/ETHUSDT/1m/ETHUSDT-1m-{date}.zip");
        }

        for (DateTime month = new(first.Year, first.Month, 1); month <= last; month = month.AddMonths(1))
        {
            string name = month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            yield return ($"funding/{name}.zip", $"futures/um/monthly/fundingRate/ETHUSDT/ETHUSDT-fundingRate-{name}.zip");
        }
    }
}
