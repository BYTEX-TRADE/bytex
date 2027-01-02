using System.CommandLine;
using System.Globalization;

namespace ExitPilot.Tools;

/// <summary>
/// The cash guide: how much money should back a short for a wait of a given length. It goes back to every day since January 2021,
/// starts a short there and notes the most money it would have needed. The answer is enough for 95 of 100 of these waits.
/// Only waits that had ended by then are counted.
/// </summary>
internal sealed class Guide
{
    public const decimal Certainty = 0.95m;

    private const string WaitHeader = "day,exit_wait_days";
    private const long Hour = 3600;
    private const int HoursPerDay = 24;

    /// <summary>Days between the exit of a validator and the unlock of its ETH.</summary>
    public const decimal UnlockDays = 1.14m;

    /// <summary>The longest time between the unlock and the payout: one whole round of the payout line.</summary>
    private const decimal RoundDays = 9m;

    /// <summary>Money left on the exchange when the stop order is hit, as a share of the short.</summary>
    private const decimal Left = 0.02m;

    private static readonly long FirstDay = Configs.Seconds("2021-01-05T00:00:00Z");

    private readonly Dictionary<long, Candle> _spot;
    private readonly Dictionary<long, Candle> _perpetual;
    private readonly Dictionary<long, decimal> _funding;

    public Guide(IEnumerable<Candle> spot, IEnumerable<Candle> perpetual, IEnumerable<(long Milliseconds, decimal Rate)> funding)
    {
        _spot = spot.ToDictionary(c => c.Start / Hour);
        _perpetual = perpetual.ToDictionary(c => c.Start / Hour);
        _funding = funding.ToDictionary(f => f.Milliseconds / (Hour * 1000), f => f.Rate);
    }

    public static Command Command()
    {
        Option<string> day = new("--day") { Description = "Day on which the validators ask to leave", DefaultValueFactory = _ => "2025-07-25" };
        Option<string> time = new("--time") { Description = "Time of that day, UTC", DefaultValueFactory = _ => "00:30:59" };
        Option<decimal?> queue = new("--queue") { Description = "Days in the exit queue. Left out, the value of that day in lists/queue-waits.csv is used" };
        Option<int> validators = new("--validators") { Description = "Number of validators", DefaultValueFactory = _ => 100 };
        Option<decimal?> price = new("--price") { Description = "Price of ETH. Left out, the last full hour before that time is used" };
        Option<string> data = Options.Data();
        Command command = new("cash", "Say how much cash should back the shorts. Needs 'download --set guide' first.") { day, time, queue, validators, price, data };
        command.SetAction(parse =>
        {
            string date = parse.GetValue(day)!;
            long now = Configs.Seconds($"{date}T{parse.GetValue(time)}Z");
            decimal wait = parse.GetValue(queue) ?? Queue(date);
            Guide guide = Load(parse.GetValue(data)!);
            int days = Longest(wait) / HoursPerDay;
            (decimal share, int waits) = guide.Share(now, wait);
            decimal eth = parse.GetValue(price) ?? guide.PriceBefore(now);
            int number = parse.GetValue(validators);
            decimal cash = share * 32m * eth * number;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{date}: {wait:0.0} days in the queue, at most {days} days until the payout. Cash for {Certainty:0%} of {waits} earlier waits of that length: {100m * share:0.0}% of the ETH, or {cash:N0} USDT for {number} x 32 ETH at {eth:0.00}."));
        });
        return command;
    }

    public static Guide Load(string folder)
    {
        List<string> files = [.. Downloads.Files("guide").Select(f => f.File)];
        IEnumerable<string> Named(string start) => files.Where(f => f.StartsWith(start, StringComparison.Ordinal)).Select(f => Path.Combine(folder, f));
        return new Guide(Named("hourly/spot").SelectMany(Prices.Candles), Named("hourly/perp").SelectMany(Prices.Candles), Named("funding/").SelectMany(Prices.Funding));
    }

    /// <summary>Days in the exit queue on a day. For a missing day it is the last known value before.</summary>
    public static decimal Queue(string day) =>
        Lists.Rows(Options.List("queue-waits.csv"), WaitHeader).TakeWhile(c => string.CompareOrdinal(c[0], day) <= 0).Select(c => Lists.Number(c[1])).Last();

    /// <summary>The longest wait to be expected, in hours, in whole days.</summary>
    public static int Longest(decimal queueDays) =>
        Math.Max(1, (int)Math.Round(queueDays + UnlockDays + RoundDays, MidpointRounding.ToEven)) * HoursPerDay;

    /// <summary>Cash as a share of the value of the ETH, and the number of earlier waits it rests on.</summary>
    public (decimal Share, int Waits) Share(long now, decimal queueDays)
    {
        int length = Longest(queueDays);
        List<decimal> needs = [];
        for (long start = FirstDay / Hour; (start + length + 1) * Hour <= now; start += HoursPerDay)
        {
            if (_spot.ContainsKey(start) && _perpetual.ContainsKey(start) && _perpetual.ContainsKey(start + length))
            {
                needs.Add(Need(start, length));
            }
        }

        if (needs.Count == 0)
        {
            throw new InvalidOperationException("No earlier wait of that length has ended yet.");
        }

        needs.Sort();
        return (needs[Math.Min(needs.Count - 1, (int)(Certainty * needs.Count))], needs.Count);
    }

    private decimal PriceBefore(long now) => _spot.TryGetValue((now / Hour) - 1, out Candle candle)
        ? candle.Close
        : throw new InvalidOperationException("The downloaded files have no price for that time. Name one with --price.");

    /// <summary>The most money that a short of 1 ETH needed during a wait, as a share of the ETH's value at the start.</summary>
    private decimal Need(long start, int length)
    {
        decimal opened = _perpetual[start].Close;
        decimal result = -Markets.PerpetualFee * opened;
        decimal most = 0m;
        decimal last = opened;
        for (long hour = start + 1; hour <= start + length; hour++)
        {
            if (_funding.TryGetValue(hour, out decimal rate))
            {
                result += rate * last;
            }

            if (_perpetual.TryGetValue(hour, out Candle candle))
            {
                most = Math.Max(most, (candle.High * (1m + Left)) - opened - result);
                last = candle.Close;
            }
        }

        return most / _spot[start].Close;
    }
}
