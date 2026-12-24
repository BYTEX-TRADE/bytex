using System.Globalization;
using System.Text;

namespace Sireadell.Clocks168;

/// <summary>
/// The arithmetic of the strategy, with no engine in it: 168 weekly trend rules that differ only in the hour of the week
/// at which they look, the share of them that say yes, and the level of the stop. Kept apart so that every figure in it
/// can be checked by hand.
/// </summary>
/// <remarks>
/// Time is counted in slots, whole hours since 1970-01-01 00:00 UTC, taken from the candle's stamp. A candle is stamped at
/// the end of its hour, so the candle that covers Sunday 23:00 to 24:00 belongs to clock 0, Monday 00:00.
/// </remarks>
public sealed class ClockRule
{
    /// <summary>Hours in a week, and so the number of clocks.</summary>
    public const int Clocks = 168;

    /// <summary>1970-01-05 00:00 UTC, the first Monday of the epoch, in hours.</summary>
    private const long FirstMonday = 96;

    private readonly Queue<decimal>[] _history = new Queue<decimal>[Clocks];
    private readonly bool[] _vote = new bool[Clocks];
    private readonly long[] _lastSample = new long[Clocks];
    private readonly LinkedList<(long Slot, decimal Close)> _highs = new();
    private readonly int _weeks;
    private readonly int _teams;
    private readonly int _team;
    private readonly decimal _stopFraction;

    /// <param name="weeks">How many earlier weekly closes a clock averages.</param>
    /// <param name="teams">Into how many equal teams the clocks are dealt: 1 is all of them together, 168 is each on its own.</param>
    /// <param name="team">The team whose votes count: the clocks whose number leaves this remainder.</param>
    /// <param name="stopFraction">How far below the best close the stop sits.</param>
    public ClockRule(int weeks, int teams, int team, decimal stopFraction)
    {
        if (weeks < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(weeks), weeks, "A clock needs at least one earlier week.");
        }

        if (teams < 1 || Clocks % teams != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(teams), teams, "The number of teams must divide 168.");
        }

        if (team < 0 || team >= teams)
        {
            throw new ArgumentOutOfRangeException(nameof(team), team, "The clock or team number must be from 0 up to the number of teams less one.");
        }

        if (stopFraction is <= 0m or >= 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(stopFraction), stopFraction, "The stop distance is a share of the price between 0 and 1.");
        }

        _weeks = weeks;
        _teams = teams;
        _team = team;
        _stopFraction = stopFraction;
        for (int k = 0; k < Clocks; k++)
        {
            _history[k] = new Queue<decimal>(weeks + 1);
            _lastSample[k] = long.MinValue;
        }
    }

    /// <summary>The slot of the last candle taken in, or null before the first.</summary>
    public long? LastSlot { get; private set; }

    /// <summary>How many clocks the team has.</summary>
    public int Members => Clocks / _teams;

    /// <summary>How many clocks of the team say yes.</summary>
    public int Votes
    {
        get
        {
            int count = 0;
            for (int k = _team; k < Clocks; k += _teams)
            {
                count += _vote[k] ? 1 : 0;
            }

            return count;
        }
    }

    /// <summary>The share of the team that says yes, 0 to 1.</summary>
    public decimal Weight => (decimal)Votes / Members;

    /// <summary>The best close the stop is measured from, or zero before the first candle.</summary>
    public decimal High => _highs.First?.Value.Close ?? 0m;

    /// <summary>The price of the resting stop.</summary>
    public decimal StopLevel => (1m - _stopFraction) * High;

    /// <summary>The clock a slot belongs to: Monday 00:00 UTC is 0, Sunday 23:00 is 167.</summary>
    public static int ClockOf(long slot) => (int)((((slot - FirstMonday) % Clocks) + Clocks) % Clocks);

    /// <summary>What one clock says now, whether or not it is in the team.</summary>
    public bool Vote(int clock) => _vote[clock];

    /// <summary>
    /// Takes in one closed candle. Only the clock of that hour decides; the others keep what they said at their own hour.
    /// </summary>
    /// <param name="slot">The candle's stamp in whole hours.</param>
    /// <param name="close">Its close.</param>
    /// <param name="holding">Whether coin is held now. While nothing is held the stop's best close starts again from this close.</param>
    /// <returns>False, and nothing changed, for a candle that is not newer than the last one.</returns>
    public bool Update(long slot, decimal close, bool holding)
    {
        if (LastSlot is { } last && slot <= last)
        {
            return false;
        }

        LastSlot = slot;

        // One missed week is forgiven; a clock that has missed two in a row has nothing current to say.
        for (int i = 0; i < Clocks; i++)
        {
            if (_vote[i] && slot - _lastSample[i] > 2 * Clocks)
            {
                _vote[i] = false;
            }
        }

        int k = ClockOf(slot);
        Queue<decimal> history = _history[k];

        // Decide first, remember after: the close is never part of the average it is compared with.
        _vote[k] = history.Count == _weeks && close * _weeks > history.Sum();
        history.Enqueue(close);
        if (history.Count > _weeks)
        {
            history.Dequeue();
        }

        _lastSample[k] = slot;

        if (!holding)
        {
            _highs.Clear();
        }

        // A monotonic queue: every entry is larger than the one behind it, so the front is the window's best.
        while (_highs.Last is { } tail && tail.Value.Close <= close)
        {
            _highs.RemoveLast();
        }

        _highs.AddLast((slot, close));
        while (_highs.First is { } head && head.Value.Slot <= slot - Clocks)
        {
            _highs.RemoveFirst();
        }

        return true;
    }

    /// <summary>After a stop every clock says no until its own hour comes round again.</summary>
    public void StopHit() => Array.Clear(_vote);

    /// <summary>Everything the rule remembers, as text: one line for the time and the stop, then one line per clock.</summary>
    public string Snapshot()
    {
        StringBuilder text = new();
        text.Append(LastSlot is { } last ? Text(last) : "-").Append('|')
            .AppendJoin(';', _highs.Select(h => $"{Text(h.Slot)}={Text(h.Close)}"));
        for (int k = 0; k < Clocks; k++)
        {
            text.Append('\n').Append(_vote[k] ? '1' : '0').Append('|').Append(Text(_lastSample[k])).Append('|')
                .AppendJoin(';', _history[k].Select(c => Text(c)));
        }

        return text.ToString();
    }

    /// <summary>Puts back what <see cref="Snapshot"/> wrote.</summary>
    public void Restore(string snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        string[] lines = snapshot.Split('\n');
        if (lines.Length != Clocks + 1)
        {
            throw new FormatException("The saved state does not have one line for each of the 168 clocks.");
        }

        string[] top = lines[0].Split('|');
        LastSlot = top[0] == "-" ? null : long.Parse(top[0], CultureInfo.InvariantCulture);
        _highs.Clear();
        foreach (string entry in top[1].Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] pair = entry.Split('=');
            _highs.AddLast((long.Parse(pair[0], CultureInfo.InvariantCulture), decimal.Parse(pair[1], CultureInfo.InvariantCulture)));
        }

        for (int k = 0; k < Clocks; k++)
        {
            string[] parts = lines[k + 1].Split('|');
            _vote[k] = parts[0] == "1";
            _lastSample[k] = long.Parse(parts[1], CultureInfo.InvariantCulture);
            _history[k].Clear();

            // A state saved with a longer average still fits a shorter one: the newest closes are kept.
            foreach (string close in parts[2].Split(';', StringSplitOptions.RemoveEmptyEntries).TakeLast(_weeks))
            {
                _history[k].Enqueue(decimal.Parse(close, CultureInfo.InvariantCulture));
            }
        }
    }

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);
}
