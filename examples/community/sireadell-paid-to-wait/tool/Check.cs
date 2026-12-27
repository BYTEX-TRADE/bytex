using System.Globalization;
using System.Text;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Data;

namespace Sireadell.PaidToWait.Tool;

/// <summary>
/// <c>check</c>: does the saved run hold when it is worked out again, did it do what the rule says, and what is it worth in
/// dollars.
/// </summary>
internal static class Check
{
    public static int Run(Dictionary<string, string> options)
    {
        long from = Program.From(options);
        string catalog = Program.Need(options, "catalog");
        Replay run = Replay.Load(Program.Need(options, "result"), catalog, from, Program.Decimal(options, "extra", "0"));
        Dollars(run, options.GetValueOrDefault("csv"));

        bool futures = run.Tickets.Count > 0;
        bool dated = run.Tickets.Any(t => t.Delivery != long.MaxValue);
        List<bool> checks = [];
        foreach ((string currency, (int compared, int points, decimal largest)) in run.Against)
        {
            // The Engine rounds each fee, payment and profit to eight decimals, so a little is allowed over the whole run.
            checks.Add(Say(compared == points && largest <= (currency == "USDT" ? 0.01m : 0.0001m), $"the Engine's {currency} curve: {compared} of {points} hours compared, largest difference {largest:0.########} {currency}"));
        }

        checks.Add(Say(run.AtOpen == run.Fills, $"fills at the open of their candle: {run.AtOpen} of {run.Fills}"));
        checks.Add(Say(run.WrongFees == 0, $"fees at the stated rates: {run.Fills - run.WrongFees} of {run.Fills}"));
        if (run.Payments > 0)
        {
            checks.Add(Say(run.WrongFunding == 0, $"funding booked as dollars sold / price x rate: {run.Payments - run.WrongFunding} of {run.Payments}"));
        }

        checks.Add(Say(run.Liquidations == 0, $"liquidations: {run.Liquidations}"));
        if (run.Fills > 0)
        {
            (int same, int waiting, int hours) = Signal(run, catalog, from, options);
            checks.Add(Say(same + waiting == hours, $"in or out as the average of the daily closes says: {same} of {hours} hours, and in {waiting} an order was waiting for a candle or for volume, or no future was trading"));
        }

        if (dated)
        {
            (int best, int sales, int near) = Choice(run, catalog);
            checks.Add(Say(best == sales, $"the future sold had the best yearly premium: {best} of {sales} sales with a choice; sales with under 30 days left, for want of another: {near}"));
        }

        if (futures)
        {
            Fixed(run);
        }

        Console.WriteLine($"orders: {run.Orders}, of which not filled in full: {run.PartOrders}");
        return checks.All(c => c) ? 0 : 1;
    }

    /// <summary>The dollar curve. It is the number to read: the Engine's own report of this run counts in coins.</summary>
    private static void Dollars(Replay run, string? csv)
    {
        List<(long At, decimal Dollars)> total = run.Total();
        Console.WriteLine($"{run.RunId}, {Markets.Stamp(total[0].At - Markets.Hour)} to {Markets.Stamp(total[^1].At)}");
        decimal opening = run.StartDollars;
        Print($"in dollars     start {opening,12:0.00}  end {total[^1].Dollars,12:0.00}  {Performance.Of(opening, total.Select(t => t.Dollars))}");
        foreach (string code in run.Codes)
        {
            List<Point> p = run.Points[code];
            decimal held = run.StartCoins[code];
            Print($"  {code,-4}         start {held * run.StartSpot[code],12:0.00}  end {p[^1].Dollars,12:0.00}  {Performance.Of(held * run.StartSpot[code], p.Select(x => x.Dollars))}");
            if (run.Tickets.Count > 0)
            {
                Print($"  {code,-4} in coins start {held,12:0.0000}  end {p[^1].Coins,12:0.0000}  {Performance.Of(held, p.Select(x => x.Coins))}  (what result.json shows)");
            }

            Print($"  {code,-4} held       start {held * run.StartSpot[code],12:0.00}  end {held * p[^1].Spot,12:0.00}  {Performance.Of(held * run.StartSpot[code], p.Select(x => held * x.Spot))}");
        }

        for (int i = 0; i < total.Count;)
        {
            int year = Year(total[i].At);
            int to = i;
            while (to < total.Count && Year(total[to].At) == year)
            {
                to++;
            }

            Print($"  {year}  {Performance.Of(i == 0 ? opening : total[i - 1].Dollars, total.Skip(i).Take(to - i).Select(t => t.Dollars))}");
            i = to;
        }

        if (csv is not null)
        {
            StringBuilder text = new("midnight_utc," + string.Join(',', run.Codes.Select(c => $"{c}_coins,{c}_spot,{c}_dollars_sold,{c}_account_dollars,{c}_held_dollars")) + ",account_dollars\n");
            Dictionary<string, Dictionary<long, Point>> by = run.Codes.ToDictionary(c => c, c => run.Points[c].ToDictionary(p => p.At));
            foreach ((long at, decimal dollars) in total.Where(t => t.At % Markets.Day == 0))
            {
                IEnumerable<string> cells = run.Codes.Select(c => by[c][at]).Zip(run.Codes, (p, c) =>
                    FormattableString.Invariant($"{p.Coins:0.00000000},{p.Spot},{p.Sold:0},{p.Dollars:0.00},{run.StartCoins[c] * p.Spot:0.00}"));
                text.Append(CultureInfo.InvariantCulture, $"{Markets.Stamp(at, "yyyy-MM-dd")},{string.Join(',', cells)},{dollars:0.00}\n");
            }

            File.WriteAllText(csv, text.ToString());
            Console.WriteLine($"daily dollar curve written to {csv}");
        }
    }

    /// <summary>
    /// While a future is sold, the coins at the future's own price must be the dollars on the ticket. This prints how far
    /// off they ever were.
    /// </summary>
    private static void Fixed(Replay run)
    {
        Point[] sold = [.. run.Points.Values.SelectMany(p => p).Where(p => p.Sold > 0m)];
        Point[] whole = [.. sold.Where(p => p.Whole)];
        int bare = run.Points.Values.SelectMany(p => p).Count(p => p.Sold == 0m && p.Out);
        Print($"hours with a future sold: {sold.Length}; still filling: {sold.Length - whole.Length}; in the others the account at the future's price was {100m * whole.Min(p => p.Drift):0.000} % to {100m * whole.Max(p => p.Drift):0.000} % off the ticket{(bare > 0 ? $"; out without a future: {bare}" : "")}");
    }

    /// <summary>Compares every hour's state with a trend worked out here from the spot candles.</summary>
    private static (int Same, int Waiting, int Hours) Signal(Replay run, string catalogPath, long from, Dictionary<string, string> options)
    {
        int days = Program.Whole(options, "days", "200");
        int lag = Program.Whole(options, "lag", "0");
        long delay = Program.Whole(options, "delay", "0") * Markets.Hour;
        int same = 0, waits = 0, hours = 0;
        MarketArchive catalog = new(catalogPath);
        bool dated = run.Tickets.Any(t => t.Delivery != long.MaxValue);
        foreach (string code in run.Codes)
        {
            // Hours in which some future of the kind this run sells had traded.
            HashSet<long> traded = [.. catalog.Instruments().Where(i => i.IsInverse && i.BaseCurrency!.Code == code && i is CryptoFuture == dated)
                .SelectMany(i => Markets.Candles(catalog, i.Id).Values).Where(b => !b.Volume.IsZero).Select(b => b.EventTime.Value)];
            SortedDictionary<long, decimal> closes = new(Markets.Candles(catalog, Markets.SpotKey(code))
                .Where(c => c.Key % Markets.Day == 0).ToDictionary(c => c.Key, c => c.Value.Close.Value));
            long[] midnights = [.. closes.Keys];
            decimal[] close = [.. closes.Values];
            Dictionary<long, bool> down = [];
            for (int i = days - 1; i + lag < close.Length; i++)
            {
                down[midnights[i + lag]] = close[i] <= close[(i - days + 1)..(i + 1)].Average();
            }

            foreach (Point p in run.Points[code])
            {
                // An order sent at one full hour is in the account at the next.
                long decided = p.At - Markets.Hour - delay;
                decided -= decided % Markets.Day;
                if (decided < from || !down.TryGetValue(decided, out bool waiting))
                {
                    continue;
                }

                hours++;
                same += waiting == p.Out ? 1 : 0;
                bool quiet = run.Tickets.Count > 0 && !Enumerable.Range(1, 3).Any(h => traded.Contains(p.At - (h * Markets.Hour)));
                if (waiting != p.Out && (p.Waiting || quiet))
                {
                    waits++;
                }
                else if (waiting != p.Out)
                {
                    Console.WriteLine($"  {code} at {Markets.Stamp(p.At)}: the rule says {(waiting ? "out" : "in")}, the account is {(p.Out ? "out" : "in")}");
                }
            }
        }

        return (same, waits, hours);
    }

    /// <summary>Asks of every first sale whether another future with 30 days or more paid a better yearly premium at that hour.</summary>
    private static (int Best, int Sales, int Near) Choice(Replay run, string catalogPath)
    {
        MarketArchive catalog = new(catalogPath);
        int best = 0, sales = 0, near = 0;
        foreach (string code in run.Codes)
        {
            Dictionary<long, Bar> spot = Markets.Candles(catalog, Markets.SpotKey(code));
            (CryptoFuture Future, Dictionary<long, Bar> Bars)[] futures = [.. catalog.Instruments().OfType<CryptoFuture>().Where(f => f.Underlying.Code == code).Select(f => (f, Markets.Candles(catalog, f.Id)))];
            foreach (Ticket ticket in run.Tickets.Where(t => t.Coin == code))
            {
                if (ticket.Delivery - ticket.SoldAt < 30L * Markets.Day)
                {
                    near++;
                    continue;
                }

                sales++;
                var choice = futures.Where(f => f.Future.Expiration.Value - ticket.SoldAt >= 30L * Markets.Day && f.Bars.TryGetValue(ticket.SoldAt, out Bar bar) && !bar.Volume.IsZero)
                    .MaxBy(f => ((f.Bars[ticket.SoldAt].Close.Value / spot[ticket.SoldAt].Close.Value) - 1m) / (f.Future.Expiration.Value - ticket.SoldAt));
                best += choice.Future?.Id == ticket.Market ? 1 : 0;
            }
        }

        return (best, sales, near);
    }

    /// <summary>A candle is stamped at its end, so the one stamped at midnight on 1 January belongs to the year before.</summary>
    private static int Year(long at) => DateTimeOffset.FromUnixTimeMilliseconds((at / 1_000_000L) - 1).UtcDateTime.Year;

    private static bool Say(bool passed, FormattableString text)
    {
        Console.WriteLine((passed ? "PASS " : "FAIL ") + FormattableString.Invariant(text));
        return passed;
    }

    private static void Print(FormattableString line) => Console.WriteLine(FormattableString.Invariant(line));
}
