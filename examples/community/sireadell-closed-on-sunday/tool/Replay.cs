using Bytex.Core.Model.Data;
using Bytex.Data;

namespace Sireadell.ClosedOnSunday.Tool;

/// <summary>
/// The candles of one market by the hour at which they ended. Whoever asks for a price says what time it is, and a candle
/// that has not ended by then is refused.
/// </summary>
public sealed class Tape
{
    private readonly SortedList<long, Bar> _bars;

    public Tape(string symbol, IEnumerable<Bar> bars, decimal lot)
    {
        Symbol = symbol;
        Lot = lot;
        _bars = new SortedList<long, Bar>(bars.ToDictionary(b => b.EventTime.Value / Markets.Hour));
        First = _bars.First(b => b.Value.Volume.Value > 0m).Key - 1;
    }

    public string Symbol { get; }

    public decimal Lot { get; }

    /// <summary>The hour in which the market's first trade falls.</summary>
    public long First { get; }

    public long Last => _bars.Keys[^1];

    public static Tape Read(string catalog, string symbol)
    {
        MarketArchive archive = new(catalog);
        decimal lot = (archive.Instrument(Markets.Key(symbol)) ?? throw new InvalidOperationException($"The catalog has no {symbol}.")).SizeIncrement.Value;
        return new Tape(symbol, archive.BarsAsync(Markets.Series(symbol)).GetAwaiter().GetResult(), lot);
    }

    /// <summary>The close of the candle that ended with an hour, as known at a later hour. Null when nothing traded in it.</summary>
    public decimal? Close(long hour, long now)
    {
        if (hour > now)
        {
            throw new InvalidOperationException($"{Symbol}: the candle that ends at {Markets.Stamp(hour)} was asked for at {Markets.Stamp(now)}.");
        }

        return _bars.TryGetValue(hour, out Bar bar) && bar.Volume.Value > 0m ? bar.Close.Value : null;
    }

    /// <summary>Whether something traded in one of the three hours before.</summary>
    public bool Alive(long now) => Enumerable.Range(0, 3).Any(back => Close(now - back, now) is not null);

    /// <summary>The first candle that begins at an hour or later: where an order sent then is filled.</summary>
    public (long End, decimal Open, decimal Volume)? Next(long now)
    {
        for (long hour = now + 1; hour <= Last; hour++)
        {
            if (_bars.TryGetValue(hour, out Bar bar))
            {
                return (hour, bar.Open.Value, bar.Volume.Value);
            }
        }

        return null;
    }
}

/// <summary>One filled order: the hour it was sent, the hour its candle ended, its price and its coins.</summary>
public readonly record struct Fill(long Sent, long End, decimal Price, decimal Coins);

/// <summary>Hours after Friday 21:00 UTC. The defaults are the rule's own.</summary>
public sealed record Hours(int Look = 47, int First = 48, int Second = 60);

/// <summary>
/// The rule written a second time, from the README and not from the strategy: one week in one market, worked out from the
/// candles alone. It does not know the Engine.
/// </summary>
public static class Replay
{
    /// <summary>The largest part of a candle's volume that an order takes. This is the Engine's default.</summary>
    private const decimal Share = 0.10m;

    /// <summary>Every Friday 21:00 UTC, moved by some days, whose week lies whole inside the candles.</summary>
    public static IEnumerable<long> Fridays(Tape tape, int shiftDays, Hours hours)
    {
        ArgumentNullException.ThrowIfNull(tape);
        ArgumentNullException.ThrowIfNull(hours);
        DateTime day = Markets.Time(tape.First).Date;
        while (day.DayOfWeek != (DayOfWeek)(((int)DayOfWeek.Friday + shiftDays) % 7) || Markets.Of(day) + 21 <= tape.First)
        {
            day = day.AddDays(1);
        }

        for (long friday = Markets.Of(day) + 21; friday + hours.Second + 1 <= tape.Last; friday += 7 * 24)
        {
            yield return friday;
        }
    }

    /// <summary>The rule's answer: is the price lower than on Friday? With one of the two prices missing the answer is no.</summary>
    public static bool Cheaper(Tape tape, long friday, long now, Hours hours)
    {
        ArgumentNullException.ThrowIfNull(tape);
        ArgumentNullException.ThrowIfNull(hours);
        return tape.Close(friday, now) is { } before && tape.Close(friday + hours.Look, now) is { } after && after < before;
    }

    /// <summary>The orders of one week that were filled. <paramref name="first"/> says when to buy; null asks the rule.</summary>
    public static List<Fill> Week(Tape tape, long friday, bool? first, decimal amount, decimal minShare = 0.05m, Hours? hours = null)
    {
        ArgumentNullException.ThrowIfNull(tape);
        hours ??= new Hours();
        long now = friday + (first ?? Cheaper(tape, friday, friday + hours.First, hours) ? hours.First : hours.Second);
        long nextFriday = friday + (7 * 24);
        decimal left = amount;
        List<Fill> fills = [];
        while (left >= minShare * amount && now < nextFriday)
        {
            if (!tape.Alive(now))
            {
                now++;
                continue;
            }

            if (tape.Next(now) is not { } candle || candle.End > nextFriday)
            {
                break;
            }

            decimal money = Math.Floor(left * 100m) / 100m;
            decimal coins = Math.Floor(Math.Min(money / candle.Open, candle.Volume * Share) / tape.Lot) * tape.Lot;
            if (coins > 0m)
            {
                fills.Add(new Fill(now, candle.End, candle.Open, coins));
                left -= coins * candle.Open;
            }

            now = candle.End;
        }

        return fills;
    }

    /// <summary>What was paid for one coin, all orders of the week together. Null when nothing was bought.</summary>
    public static decimal? Price(IReadOnlyCollection<Fill> fills)
    {
        ArgumentNullException.ThrowIfNull(fills);
        return fills.Count == 0 ? null : fills.Sum(f => f.Price * f.Coins) / fills.Sum(f => f.Coins);
    }
}
