using Bytex.Core.Model.Primitives;

namespace Floorkeeper.Strategies.Floor;

/// <summary>
/// Says when the rule is due. The day is cut into equal slots counted from 1970 in UTC, and each slot gets one check, at the first
/// candle that arrives in it. A missing candle or an unfinished order only moves the check to a later candle of the same slot.
/// </summary>
public sealed class CheckClock
{
    private readonly long _slotLength;
    private long? _lastSlot;

    public CheckClock(int everyHours) => _slotLength = everyHours * UnixNanos.NanosPerHour;

    /// <summary>True until <see cref="MarkDone"/> is called for this slot. The first check is always due.</summary>
    public bool IsDue(UnixNanos barClose) => _lastSlot is not { } last || Slot(barClose) > last;

    public void MarkDone(UnixNanos barClose) => _lastSlot = Slot(barClose);

    private long Slot(UnixNanos time) => time.Value / _slotLength;
}
