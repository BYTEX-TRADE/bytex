namespace Sireadell.PokerRegret;

/// <summary>The closes of one UTC day.</summary>
/// <param name="Day">Days since 1 January 1970, UTC.</param>
/// <param name="Btc">The last BTC close known at the end of the day.</param>
/// <param name="Eth">The same for ETH.</param>
/// <param name="Complete">False when a coin's last candle of the day never came and an earlier close stands in for it.</param>
public sealed record DayEnd(long Day, decimal Btc, decimal Eth, bool Complete);

/// <summary>
/// Turns the hourly candles of two coins into day ends. A candle is stamped at its end, so the one stamped 00:00 closes
/// the day before. A day ends when both coins have delivered that candle. If one never comes, the first later candle of
/// either coin ends the day, with the last close known.
/// </summary>
public sealed class DayClock
{
    public const long Nanos = 86_400_000_000_000L;
    public const int Coins = 2;

    private readonly decimal[] _close = new decimal[Coins];
    private readonly long[] _at = new long[Coins];
    private long _open = -1;

    /// <summary>The day a candle belongs to.</summary>
    public static long DayOf(long stamp) => (stamp - 1) / Nanos;

    /// <summary>Takes one candle and returns the days it ends: usually none, at most two.</summary>
    public IReadOnlyList<DayEnd> Add(int coin, long at, decimal close)
    {
        List<DayEnd> ends = [];
        long day = DayOf(at);
        if (_open >= 0 && day > _open)
        {
            Finish(ends, complete: false);
        }

        _open = day;
        _close[coin] = close;
        _at[coin] = at;
        long midnight = (day + 1) * Nanos;
        if (_at[0] == midnight && _at[1] == midnight)
        {
            Finish(ends, complete: true);
        }

        return ends;
    }

    private void Finish(List<DayEnd> ends, bool complete)
    {
        // Before both coins have a price there is nothing to compare.
        if (_close[0] > 0m && _close[1] > 0m)
        {
            ends.Add(new DayEnd(_open, _close[0], _close[1], complete));
        }

        _open = -1;
    }

    public string Save() => string.Join('|', Text.Of(_close), Text.Of(_at[0]), Text.Of(_at[1]), Text.Of(_open));

    public void Load(string state)
    {
        ArgumentNullException.ThrowIfNull(state);
        string[] f = state.Split('|');
        Text.Decimals(f[0]).CopyTo(_close, 0);
        _at[0] = Text.Long(f[1]);
        _at[1] = Text.Long(f[2]);
        _open = Text.Long(f[3]);
    }
}
