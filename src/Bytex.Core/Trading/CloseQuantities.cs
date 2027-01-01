using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Core.Trading;

/// <summary>
/// The sizes of the orders that close a position. A position built from several orders can be larger than
/// <see cref="Instrument.MaxQuantity"/>, and one order for the whole of it is denied, so it is closed in parts
/// that each fit.
/// </summary>
internal static class CloseQuantities
{
    internal static IReadOnlyList<Quantity> Of(Instrument? instrument, Quantity position)
    {
        if (instrument?.MaxQuantity is not { } max || position <= max)
        {
            return [position];
        }

        decimal step = instrument.SizeIncrement.Value;
        decimal Stepped(decimal value) => step > 0m ? Math.Floor(value / step) * step : value;

        decimal part = Stepped(max.Value);
        if (part <= 0m)
        {
            return [position];
        }

        decimal minimum = instrument.MinQuantity?.Value ?? 0m;
        decimal remaining = Stepped(position.Value);
        List<Quantity> parts = new();
        while (remaining > part)
        {
            // Leave enough for the last order to reach the venue's minimum.
            decimal take = remaining - part < minimum ? Stepped(remaining - minimum) : part;
            parts.Add(new Quantity(take, instrument.SizePrecision));
            remaining -= take;
        }

        parts.Add(new Quantity(remaining, instrument.SizePrecision));
        return parts;
    }
}
