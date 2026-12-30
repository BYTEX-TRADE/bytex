using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;

namespace SegregatedCarry;

public sealed partial class SegregatedCarryStrategy
{
    private decimal Step(int i) => Math.Max(_spot[i].SizeIncrement.Value, _perp[i].SizeIncrement.Value);

    private void CancelOnMissingBar(Tick tick)
    {
        for (int i = 0; i < Config.Assets.Count; i++)
        {
            if (tick.Fresh[i])
            {
                continue;
            }

            foreach (string id in _state.Assets[i].Working)
            {
                if (Cache.Order(new ClientOrderId(id)) is { IsClosed: false } order)
                {
                    Note(tick, "cancel_missing_bar", i, id);
                    CancelOrder(order);
                }
            }
        }
    }

    /// <summary>Unequal legs (expired leg, liquidation, missing bar): the longer one is trimmed to the shorter.</summary>
    private void Reconcile(Tick tick)
    {
        for (int i = 0; i < Config.Assets.Count; i++)
        {
            decimal gap = tick.SpotQty[i] - tick.PerpQty[i];
            if (gap == 0m || tick.Locked[i])
            {
                continue;
            }

            AssetState a = _state.Assets[i];
            tick.Target[i] = Math.Min(tick.SpotQty[i], tick.PerpQty[i]);
            tick.Locked[i] = true; // nothing else until the legs match
            if (gap > 0m && a.SpotTime == tick.Stamp)
            {
                Note(tick, "repair", i, Invariant($"sell spot {gap}"));
                Send(i, spot: true, OrderSide.Sell, gap, reduce: true);
            }
            else if (gap < 0m && a.PerpTime == tick.Stamp)
            {
                Note(tick, "repair", i, Invariant($"buy perp {-gap}"));
                Send(i, spot: false, OrderSide.Buy, -gap, reduce: true);
            }
        }
    }

    private void Reduce(Tick tick, int i, decimal quantity, string reason, string detail)
    {
        if (quantity <= 0m)
        {
            return;
        }

        Note(tick, reason, i, Invariant($"qty={quantity} {detail}"));
        tick.Locked[i] = true;
        tick.Target[i] = Math.Min(tick.SpotQty[i], tick.PerpQty[i]) - quantity;
        Send(i, spot: true, OrderSide.Sell, quantity, reduce: true);
        Send(i, spot: false, OrderSide.Buy, quantity, reduce: true);
    }

    private void Open(Tick tick, int i, decimal raw, string reason, string detail)
    {
        AssetState a = _state.Assets[i];
        decimal q = RiskEngine.Lattice(raw, Step(i), up: false);
        if (!Orderable(_spot[i], q, a.SpotClose * (1m + Config.OpenBand)) || !Orderable(_perp[i], q, a.PerpClose * (1m - Config.OpenBand)))
        {
            return;
        }

        Note(tick, reason, i, Invariant($"qty={q} {detail}"));
        tick.Locked[i] = true;
        tick.Target[i] = Math.Min(tick.SpotQty[i], tick.PerpQty[i]) + q;
        // At the rounded limit price, as the venue reserves it, plus a cent for its own rounding.
        tick.SpotReserved += (q * _spot[i].MakePrice(a.SpotClose * (1m + Config.OpenBand)).Value * (1m + Config.SpotTakerFee)) + 0.01m;
        Send(i, spot: true, OrderSide.Buy, q, reduce: false);
        Send(i, spot: false, OrderSide.Sell, q, reduce: false);
    }

    private static bool Orderable(Instrument instrument, decimal quantity, decimal price) =>
        quantity > 0m && quantity >= (instrument.MinQuantity?.Value ?? 0m) && quantity * price >= (instrument.MinNotional?.Amount ?? 0m);

    /// <summary>Limit AtTheOpen through the last close: fills at the next bar's open, or expires outside the band.</summary>
    private void Send(int i, bool spot, OrderSide side, decimal quantity, bool reduce)
    {
        Instrument instrument = spot ? _spot[i] : _perp[i];
        AssetState a = _state.Assets[i];
        decimal band = reduce ? Config.ReduceBand : Config.OpenBand;
        decimal price = (spot ? a.SpotClose : a.PerpClose) * (side == OrderSide.Buy ? 1m + band : 1m - band);
        LimitOrder order = OrderFactory.Limit(instrument.Id, side, instrument.MakeQuantity(quantity, roundDown: true),
            instrument.MakePrice(price), TimeInForce.AtTheOpen, reduceOnly: reduce);
        a.Working.Add(order.ClientOrderId.Value);
        SubmitOrder(order);
    }

    private int AssetOf(MarketKey key)
    {
        for (int i = 0; i < Config.Assets.Count; i++)
        {
            if (Config.Assets[i].Spot == key || Config.Assets[i].Perp == key)
            {
                return i;
            }
        }

        return -1;
    }

    protected override void OnOrderEvent(OrderEvent e)
    {
        string? kind = e switch { OrderDenied => "denied", OrderRejected => "rejected", OrderExpired => "expired", _ => null };
        if (kind is not null)
        {
            string reason = e is OrderDenied d ? d.Reason : e is OrderRejected r ? r.Reason : "";
            Note(kind, AssetOf(e.MarketKey), e.MarketKey.Value + " " + reason);
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (Cache.Order(e.ClientOrderId) is { } order && order.Tags.Contains(SimulatedExchange.LiquidationTag) && AssetOf(e.MarketKey) is var i and >= 0)
        {
            _state.Assets[i].CooldownUntil = Now + (Config.CooldownHours * Hour);
            Note("liquidation", i, Invariant($"{e.MarketKey.Value} qty={e.LastQty.Value} px={e.LastPx.Value}"));
        }
    }
}
