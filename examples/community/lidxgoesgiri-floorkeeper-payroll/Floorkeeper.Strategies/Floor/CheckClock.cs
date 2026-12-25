using Bytex.Core.Model.Primitives;

namespace Floorkeeper.Strategies.Floor;

/// <summary>
/// Says when the rule is due. The day is cut into equal slots counted from 1970 in UTC, and each slot gets one check, at the first
/// candle that arrives in it. A missing candle or an unfinished order only moves the check to a later candle of the same slot.
/// </summary>
public sealed class CheckClock
{
    private readonly long _slotLength;

    public CheckClock(int everyHours) => _slotLength = everyHours * UnixNanos.NanosPerHour;

    /// <summary>The candle that brought the last check.</summary>
    public UnixNanos? LastCheck { get; set; }

    /// <summary>True until <see cref="LastCheck"/> is in this slot. The first check is always due.</summary>
    public bool IsDue(UnixNanos barClose) => LastCheck is not { } last || Slot(barClose) > Slot(last);

    private long Slot(UnixNanos time) => time.Value / _slotLength;
}
