using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Core.Trading;

/// <summary>
/// A spot position quantity is the coins that arrived, which is the fill minus a base-currency fee.
/// The close sells that quantity. When the venue balance is smaller, the close sells the balance.
/// Subtracting the fee again leaves the fee as an open position and the next entry never goes out.
/// </summary>
internal static class SpotSellable
{
    internal static decimal Base(Instrument instrument, decimal booked, decimal? cashBase = null)
    {
        decimal qty = Math.Abs(booked);
        if (qty <= 0m)
        {
            return 0m;
        }

        if (cashBase is > 0m && cashBase.Value < qty)
        {
            qty = cashBase.Value;
        }

        decimal step = instrument.SizeIncrement.Value;
        decimal stepped = step > 0m ? Math.Floor(qty / step) * step : qty;
        return stepped > 0m ? stepped : 0m;
    }
}
