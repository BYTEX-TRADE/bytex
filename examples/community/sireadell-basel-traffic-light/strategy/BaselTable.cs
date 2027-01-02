namespace Sireadell.BaselTrafficLight;

/// <summary>The three zones of the supervisory table, and the state before there is a record to judge.</summary>
public enum Zone
{
    /// <summary>Fewer than 250 forecasts have been graded.</summary>
    NoRecord,

    Green,

    Yellow,

    Red,
}

/// <summary>
/// Table 2 of the Basel Committee's January 1996 backtesting paper: how much is added to the multiplier of 3 for the
/// number of exceptions in the last 250 graded days.
/// </summary>
public static class BaselTable
{
    /// <summary>The sample the table was drawn up for. Its zone boundaries hold for this number and no other.</summary>
    public const int RecordDays = 250;

    /// <summary>The least multiplier.</summary>
    public const decimal Base = 3m;

    /// <summary>The red zone's multiplier. It is also used while the record is incomplete, which is this strategy's own rule.</summary>
    public const decimal Highest = 4m;

    public static decimal Multiplier(int exceptions)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(exceptions);
        return exceptions switch
        {
            <= 4 => 3.00m,
            5 => 3.40m,
            6 => 3.50m,
            7 => 3.65m,
            8 => 3.75m,
            9 => 3.85m,
            _ => 4.00m,
        };
    }

    public static Zone ZoneOf(int exceptions, int gradedDays)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(exceptions);
        if (gradedDays < RecordDays)
        {
            return Zone.NoRecord;
        }

        return exceptions switch
        {
            <= 4 => Zone.Green,
            <= 9 => Zone.Yellow,
            _ => Zone.Red,
        };
    }
}
