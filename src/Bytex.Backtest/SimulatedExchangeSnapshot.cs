using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;

namespace Bytex.Backtest;

internal sealed record SimulatedEventSnapshot(string Kind, JsonElement Data);
internal sealed record SimulatedOrderSnapshot(VenueOrderId NativeId, IReadOnlyList<SimulatedEventSnapshot> Events,
    IReadOnlyList<ClientOrderId> Linked);
internal sealed record SimulatedBalanceSnapshot(Currency Currency, decimal Amount);
internal sealed record SimulatedPositionSnapshot(MarketKey Instrument, decimal SignedQuantity, decimal AveragePrice);
internal sealed record SimulatedHedgeSnapshot(MarketKey Instrument, decimal SignedQuantity, decimal AveragePrice, PositionId? Position);
internal sealed record SimulatedOwnerSnapshot(MarketKey Instrument, ModuleHostId Trader, StrategyId Strategy);
internal sealed record SimulatedVenueSnapshot(Venue Venue, AccountType AccountType, OmsType OmsType,
    IReadOnlyList<SimulatedBalanceSnapshot> Balances, IReadOnlyList<SimulatedPositionSnapshot> Positions,
    IReadOnlyList<SimulatedOrderSnapshot> Orders, IReadOnlyList<SimulatedOwnerSnapshot> Owners,
    long VenueOrderCounter, long TradeCounter, IReadOnlyList<ClientOrderId>? PendingChildren = null,
    IReadOnlyList<SimulatedHedgeSnapshot>? Hedges = null);

public sealed partial class SimulatedExchange
{
    internal SimulatedVenueSnapshot CaptureDurableState()
    {
        if (_inflight.Count != 0 || _config.Modules.Count != 0)
        { throw new NotSupportedException("Durable sandbox recovery cannot discard pending latency or module state."); }
        var orders = _engines.Values.SelectMany(engine => engine.OpenOrders.Select(order =>
            new SimulatedOrderSnapshot(engine.VenueOrderIdFor(order.ClientOrderId)
                ?? throw new InvalidDataException("Open sandbox order has no native identity."),
                order.Events.Select(e => new SimulatedEventSnapshot(e.GetType().Name,
                    JsonSerializer.SerializeToElement(e, e.GetType(), BytexJson.Options))).ToArray(),
                order.LinkedOrderIds.Union(_restoredLinks.GetValueOrDefault(order.ClientOrderId) ?? []).ToArray())))
            .Concat(_pendingChildren.Select(order => new SimulatedOrderSnapshot(
                _announcedChildren.TryGetValue(order.ClientOrderId, out var announced) ? announced
                    : throw new InvalidDataException("Pending sandbox child has no announced native identity."),
                order.Events.Select(e => new SimulatedEventSnapshot(e.GetType().Name,
                    JsonSerializer.SerializeToElement(e, e.GetType(), BytexJson.Options))).ToArray(),
                order.LinkedOrderIds.Union(_restoredLinks.GetValueOrDefault(order.ClientOrderId) ?? []).ToArray()))).ToArray();
        return new(Venue, _config.AccountType, _config.OmsType,
            _balances.Select(row => new SimulatedBalanceSnapshot(row.Key, row.Value)).ToArray(),
            _positions.Where(row => row.Value.SignedQuantity != 0).Select(row =>
                new SimulatedPositionSnapshot(row.Key, row.Value.SignedQuantity, row.Value.AvgPx)).ToArray(), orders,
            _owners.Select(row => new SimulatedOwnerSnapshot(row.Key, row.Value.ModuleHostId, row.Value.StrategyId)).ToArray(),
            _venueOrderCount, _tradeCount, _pendingChildren.Select(order => order.ClientOrderId).ToArray(),
            // A hedging venue settles a close against the leg it reduces, so the legs are venue state too.
            _hedges.SelectMany(row => row.Value.Where(leg => leg.SignedQuantity != 0m).Select(leg => new SimulatedHedgeSnapshot(row.Key,
                leg.SignedQuantity, leg.AvgPx, leg.PositionId ?? (leg.Origin is { } origin ? _services.Cache.PositionIdFor(origin.ClientOrderId) : null))))
                .ToArray());
    }
    internal IReadOnlyList<Order> RestoreDurableState(SimulatedVenueSnapshot snapshot)
    {
        if (snapshot.Venue != Venue || snapshot.AccountType != _config.AccountType || snapshot.OmsType != _config.OmsType
            || snapshot.VenueOrderCounter < 0 || snapshot.TradeCounter < 0 || _engines.Values.Any(engine => engine.OpenOrderCount != 0)
            || _positions.Count != 0 || _hedges.Count != 0 || _inflight.Count != 0 || _config.Modules.Count != 0)
        { throw new InvalidDataException("Durable sandbox state is incompatible with this fresh venue."); }
        if (snapshot.Balances.Select(row => row.Currency).Distinct().Count() != snapshot.Balances.Count
            || snapshot.Positions.Select(row => row.Instrument).Distinct().Count() != snapshot.Positions.Count
            || snapshot.Owners.Select(row => row.Instrument).Distinct().Count() != snapshot.Owners.Count)
        { throw new InvalidDataException("Duplicate durable sandbox scope."); }
        Order[] orders = snapshot.Orders.Select(DecodeDurableOrder).ToArray();
        if (orders.Select(order => order.ClientOrderId).Distinct().Count() != orders.Length
            || snapshot.Orders.Select(order => order.NativeId).Distinct().Count() != orders.Length)
        { throw new InvalidDataException("Duplicate durable sandbox order identity."); }
        foreach (var position in snapshot.Positions)
        {
            if (!_instruments.TryGetValue(position.Instrument, out var instrument) || position.SignedQuantity == 0
                || position.AveragePrice <= 0 || instrument.MakeQuantity(Math.Abs(position.SignedQuantity)).Value != Math.Abs(position.SignedQuantity))
            { throw new InvalidDataException("Invalid durable sandbox native position."); }
        }
        SimulatedHedgeSnapshot[] hedges = (snapshot.Hedges ?? []).ToArray();
        if (hedges.Length != 0 && _config.OmsType != OmsType.Hedging
            || hedges.Any(leg => !_instruments.ContainsKey(leg.Instrument) || leg.SignedQuantity == 0 || leg.AveragePrice <= 0))
        { throw new InvalidDataException("Invalid durable sandbox hedge leg."); }
        foreach (var owner in snapshot.Owners)
        { if (!_instruments.ContainsKey(owner.Instrument)) { throw new InvalidDataException("Unknown durable sandbox ownership instrument."); } }
        foreach (var order in orders)
        { if (!_instruments.ContainsKey(order.MarketKey) || order.MarketKey.Venue != Venue)
            { throw new InvalidDataException("Foreign durable sandbox order instrument."); } }
        ClientOrderId[] pending = (snapshot.PendingChildren ?? []).ToArray();
        var byId = orders.ToDictionary(order => order.ClientOrderId);
        if (pending.Distinct().Count() != pending.Length) { throw new InvalidDataException("Duplicate pending child identity."); }
        foreach (var id in pending)
        {
            if (!byId.TryGetValue(id, out var child) || child.Status != OrderStatus.Accepted || child.FilledQuantity.Value != 0
                || child.ParentOrderId is not { } parentId || !byId.TryGetValue(parentId, out var parent)
                || parent.Contingency != ContingencyType.Oto || pending.Contains(parentId)
                || child.MarketKey != parent.MarketKey || child.ModuleHostId != parent.ModuleHostId || child.StrategyId != parent.StrategyId)
            { throw new InvalidDataException("Pending sandbox child lacks its exact live parent ownership."); }
        }
        // All evidence is decoded and validated before modifying this fresh exchange.
        _balances.Clear();
        foreach (var balance in snapshot.Balances) { _balances.Add(balance.Currency, balance.Amount); }
        foreach (var position in snapshot.Positions)
        { _positions.Add(position.Instrument, new VenuePosition(position.SignedQuantity, position.AveragePrice)); }
        foreach (var leg in hedges)
        {
            if (!_hedges.TryGetValue(leg.Instrument, out var legs)) { _hedges.Add(leg.Instrument, legs = []); }
            legs.Add(new VenuePosition(leg.SignedQuantity, leg.AveragePrice) { RestoredPositionId = leg.Position });
        }
        foreach (var owner in snapshot.Owners) { _owners.Add(owner.Instrument, (owner.Trader, owner.Strategy)); }
        _venueOrderCount = snapshot.VenueOrderCounter; _tradeCount = snapshot.TradeCounter;
        for (int index = 0; index < orders.Length; index++)
        {
            Order order = orders[index]; var evidence = snapshot.Orders[index];
            if (!pending.Contains(order.ClientOrderId)) { RestoreOrder(order, evidence.NativeId, evidence.Linked); continue; }
            _orders.Add(order.ClientOrderId, order); _pendingChildren.Add(order);
            _announcedChildren.Add(order.ClientOrderId, evidence.NativeId);
            if (evidence.Linked.Count > 0) { _restoredLinks.Add(order.ClientOrderId, evidence.Linked); }
            Reserve(order, order.LeavesQuantity);
        }
        return orders;
    }
    internal static Order DecodeDurableOrder(SimulatedOrderSnapshot snapshot)
    {
        Order order = DecodeDurableEvents(snapshot.Events);
        if (order.IsClosed || order.VenueOrderId != snapshot.NativeId || snapshot.NativeId.Value.Length == 0)
        { throw new InvalidDataException("Durable sandbox order is not the exact open native order."); }
        return order;
    }
    internal static Order DecodeDurableEvents(IReadOnlyList<SimulatedEventSnapshot> snapshots)
    {
        var known = typeof(OrderEvent).Assembly.GetTypes().Where(type => !type.IsAbstract && typeof(OrderEvent).IsAssignableFrom(type))
            .ToDictionary(type => type.Name, StringComparer.Ordinal);
        var events = snapshots.Select(row => known.TryGetValue(row.Kind, out var type)
            ? (OrderEvent)(JsonSerializer.Deserialize(row.Data.GetRawText(), type, BytexJson.Strict)
                ?? throw new InvalidDataException("Missing sandbox order event."))
            : throw new InvalidDataException("Unknown sandbox order event.")).ToArray();
        return OrderUnpacker.FromEvents(events);
    }
}
