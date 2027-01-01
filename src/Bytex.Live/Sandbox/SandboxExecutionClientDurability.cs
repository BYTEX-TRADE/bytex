using System.Security.Cryptography;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Serialization;

namespace Bytex.Live.Sandbox;

public sealed partial class SandboxExecutionClient
{
    private SandboxDurableStore? _durable;
    private string? _durableMetadata;
    private bool _durableReady;
    private bool _durabilityFailed;
    private bool _durableStartHalted;
    private Action? _durableHalt;
    private Func<bool>? _durableIsHalted;
    private long _checkpointRevision;
    private long _savedCheckpointRevision;
    private bool _restoredCheckpoint;
    private Bytex.Core.Model.Commands.SubmitOrder? _approvedReduction;
    internal bool RecoveryCloseOnly { get; private set; }
    internal bool RecoveryReady => RecoveryCloseOnly && _restoredCheckpoint && _durableReady && IsConnected;

    internal void RequireRecoveryCloseOnly()
    {
        if (_durable is null || IsConnected || !_durableStartHalted || _durableReady)
        {
            throw new InvalidOperationException("Recovery requires a halted durable venue before connection.");
        }
        RecoveryCloseOnly = true;
    }

    // Only the exact command issued by the shutdown owner is eligible. A strategy cannot opt in with a tag.
    internal void SendRecoveryReduction(Bytex.Core.Model.Commands.SubmitOrder command, Action dispatch)
    {
        if (!RecoveryReady || _approvedReduction is not null || !command.Order.IsReduceOnly)
        {
            throw new InvalidOperationException("No authorized recovery reduction.");
        }
        _approvedReduction = command;
        try { dispatch(); }
        finally { _approvedReduction = null; }
    }

    internal bool OwnsDurableStore => _durable is not null;
    internal void AttachDurableStore(string directory, bool startHalted, Action halt, Func<bool> isHalted)
    {
        if (_config.Latency != TimeSpan.Zero || _config.ProbFillOnLimit is not (0m or 1m) || _config.ProbSlippage is not (0m or 1m))
        {
            throw new NotSupportedException("Durable sandbox requires zero latency and deterministic fill settings.");
        }
        if (_durable != null) { throw new InvalidOperationException("Sandbox durable owner already attached."); }
        string scope = JsonSerializer.Serialize(new { trader = Services.ModuleHostId, client = ClientId, account = AccountId, Venue }, BytexJson.Options);
        _durable = new(Path.Combine(directory, "sandbox"), scope, AccountId.Value); _durableStartHalted = startHalted; _durableHalt = halt; _durableIsHalted = isHalted;
    }
    private void RestoreCheckpoint()
    {
        if (_durable == null) { return; }
        var instruments = Services.Cache.Instruments(Venue).OrderBy(instrument => instrument.Id.Value, StringComparer.Ordinal).Select(instrument => new
        {
            kind = instrument.GetType().Name, instrument.Id, instrument.RawSymbol, instrument.AssetClass, instrument.InstrumentClass,
            instrument.BaseCurrency, instrument.QuoteCurrency, instrument.SettlementCurrency, instrument.Multiplier, instrument.IsInverse,
            instrument.PricePrecision, instrument.SizePrecision, instrument.PriceIncrement, instrument.SizeIncrement, instrument.MakerFee, instrument.TakerFee,
            instrument.LotSize, instrument.MinQuantity, instrument.MaxQuantity, instrument.MinNotional, instrument.MaxNotional,
            instrument.MinPrice, instrument.MaxPrice, instrument.MarginInit, instrument.MarginMaint, instrument.MarginSource, instrument.MaxLeverage
        });
        _durableMetadata = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { config = _config, instruments }, BytexJson.Options)));
        var document = _durable.Read();
        if (document is null)
        {
            if (RecoveryCloseOnly) { throw new InvalidDataException("A recovery close requires a retained checkpoint."); }
            return;
        }
        if (!_durableStartHalted || document.Metadata != _durableMetadata || Services.Cache is not Cache cache)
        { throw new InvalidDataException("Sandbox recovery requires an initially halted node, identical configuration/metadata and kernel cache."); }
        Order[] hostOrders = document.HostOrders.Select(SimulatedExchange.DecodeDurableEvents).ToArray();
        var positions = document.HostPositions.Select(events =>
        {
            if (events.Count == 0) { throw new InvalidDataException("Empty durable position history."); }
            var instrument = cache.Instrument(events[0].MarketKey) ?? throw new InvalidDataException("Missing durable position instrument.");
            Position position = new(instrument, events[0]);
            foreach (var fill in events.Skip(1))
            {
                if (fill.PositionId != position.Id || fill.AccountId != AccountId || fill.ModuleHostId != Services.ModuleHostId || fill.StrategyId != position.StrategyId)
                { throw new InvalidDataException("Conflicting durable position ownership."); }
                position.Apply(fill);
            }
            return position;
        }).ToArray();
        if (hostOrders.Any(order => order.ModuleHostId != Services.ModuleHostId || order.MarketKey.Venue != Venue
                || order.AccountId.HasValue && order.AccountId != AccountId)
            || positions.Any(position => position.ModuleHostId != Services.ModuleHostId || position.AccountId != AccountId || position.MarketKey.Venue != Venue)
            || hostOrders.Select(order => order.ClientOrderId).Distinct().Count() != hostOrders.Length
            || positions.Select(position => position.Id).Distinct().Count() != positions.Length
            || !HoldsOnlyCheckpointState(cache, hostOrders, positions))
        { throw new InvalidDataException("Sandbox host checkpoint has duplicate/foreign or preexisting state."); }
        var host = hostOrders.ToDictionary(order => order.ClientOrderId);
        foreach (var native in document.Venue.Orders)
        {
            var order = SimulatedExchange.DecodeDurableOrder(native);
            if (!host.TryGetValue(order.ClientOrderId, out var matching) || !SameOrder(matching, order))
            { throw new InvalidDataException("Sandbox native and host order evidence differ."); }
        }
        if (hostOrders.Count(order => order.IsOpen) != document.Venue.Orders.Count)
        {
            throw new InvalidDataException("An open host order is missing its native sandbox evidence.");
        }
        foreach (var native in document.Venue.Positions)
        {
            if (positions.Where(position => position.MarketKey == native.Instrument).Sum(position => position.SignedQuantity) != native.SignedQuantity)
            { throw new InvalidDataException("Sandbox native and host position evidence differ."); }
        }
        // Native evidence is a market net. Equal opposing host legs need no native net row.
        foreach (var group in positions.Where(position => position.IsOpen).GroupBy(position => position.MarketKey))
        {
            if (group.Sum(position => position.SignedQuantity) != 0m && !document.Venue.Positions.Any(native => native.Instrument == group.Key))
            { throw new InvalidDataException("Sandbox host position has no native evidence."); }
        }
        var nativeOrders = _exchange.RestoreDurableState(document.Venue).ToDictionary(order => order.ClientOrderId);
        foreach (var position in positions.Where(position => cache.Position(position.Id) is null)) { cache.AddPosition(position); }
        var restoredOrders = hostOrders.Select(order => nativeOrders.GetValueOrDefault(order.ClientOrderId) ?? order).ToArray();
        foreach (var order in restoredOrders)
        {
            if (cache.Order(order.ClientOrderId) is null) { cache.AddOrder(order, order.PositionId); }
            // The venue matches its own instance of a working order, so the cache has to hold that one.
            else if (nativeOrders.ContainsKey(order.ClientOrderId)) { cache.ReplaceOrder(order); }
        }
        foreach (var group in restoredOrders.Where(order => order.OrderListId.HasValue).GroupBy(order => order.OrderListId!.Value))
        {
            cache.AddOrderList(new OrderList(group.Key, group.Select(order => cache.Order(order.ClientOrderId)!).ToArray()));
        }
        _restoredCheckpoint = true;
        _restored = true;
    }

    // A node with a persisted cache has loaded the same history from its database before this runs. That is accepted
    // where it says what the checkpoint says. An order that was never submitted (denied, or held by the emulator) is not
    // the venue's: the database records it as it happens, while the checkpoint is only written for venue activity.
    private bool HoldsOnlyCheckpointState(Cache cache, Order[] orders, Position[] positions)
    {
        var savedOrders = orders.ToDictionary(order => order.ClientOrderId);
        var savedPositions = positions.ToDictionary(position => position.Id);
        return cache.Orders(Venue).All(held => savedOrders.TryGetValue(held.ClientOrderId, out var saved)
                ? NeverSubmitted(held) && NeverSubmitted(saved) && held.StrategyId == saved.StrategyId && held.ModuleHostId == saved.ModuleHostId
                    || SameOrder(saved, held)
                : NeverSubmitted(held) && held.ModuleHostId == Services.ModuleHostId)
            && cache.Positions(Venue).All(held => savedPositions.TryGetValue(held.Id, out var saved)
                && saved.AccountId == held.AccountId && saved.SignedQuantity == held.SignedQuantity
                && saved.Events.Select(fill => fill.TradeId).SequenceEqual(held.Events.Select(fill => fill.TradeId)));
    }

    private static bool NeverSubmitted(Order order) => order.Events.All(e => e is not OrderSubmitted);

    private static bool SameOrder(Order left, Order right) =>
        left.Status == right.Status && left.FilledQuantity == right.FilledQuantity && left.Quantity == right.Quantity
        && left.VenueOrderId == right.VenueOrderId && left.ModuleHostId == right.ModuleHostId && left.StrategyId == right.StrategyId
        && left.MarketKey == right.MarketKey && left.AccountId == right.AccountId && left.PositionId == right.PositionId
        && left.Side == right.Side && left.Type == right.Type && left.TimeInForce == right.TimeInForce && left.Price == right.Price
        && left.TriggerPrice == right.TriggerPrice && left.ExpireTime == right.ExpireTime && left.DisplayQuantity == right.DisplayQuantity
        && left.IsPostOnly == right.IsPostOnly && left.IsReduceOnly == right.IsReduceOnly && left.IsQuoteQuantity == right.IsQuoteQuantity
        && left.EmulationTrigger == right.EmulationTrigger && left.TriggerMarketKey == right.TriggerMarketKey
        && left.Contingency == right.Contingency && left.ParentOrderId == right.ParentOrderId && left.OrderListId == right.OrderListId
        && left.LinkedOrderIds.SequenceEqual(right.LinkedOrderIds);

    internal void OnHostReconciled()
    {
        if (_durable is null) { return; }
        if (_durabilityFailed) { throw new IOException("Sandbox durable owner requires a fresh recovery generation."); }
        HandOverRestoredOrders(); _durableReady = true; SaveCheckpoint();
    }
    private void SaveCheckpoint()
    {
        if (_durable == null || !_durableReady) { return; }
        long revision = _checkpointRevision;
        try
        {
            var orders = Services.Cache.Orders(Venue).Select(order => (IReadOnlyList<SimulatedEventSnapshot>)order.Events.Select(e =>
                new SimulatedEventSnapshot(e.GetType().Name, JsonSerializer.SerializeToElement(e, e.GetType(), BytexJson.Options))).ToArray()).ToArray();
            var positions = Services.Cache.Positions(Venue).Where(position => position.AccountId == AccountId)
                .Select(position => (IReadOnlyList<Bytex.Core.Model.Events.OrderFilled>)position.Events.ToArray()).ToArray();
            _durable.Save(new(1, _durable.Scope, _durableMetadata!, _exchange.CaptureDurableState(), orders, positions));
            _savedCheckpointRevision = revision;
        }
        catch { _durabilityFailed = true; _durableReady = false; _durableHalt?.Invoke(); NotifyDisconnected("SANDBOX_DURABILITY_RECOVERY_REQUIRED"); throw; }
    }

    private void SaveChangedCheckpoint()
    {
        // Market prices and order-book depth are transient. A simulated fill, order update or
        // account change still has to be durable before its market-data handler returns.
        if (_checkpointRevision != _savedCheckpointRevision) { SaveCheckpoint(); }
    }
    internal bool VerifyCleanup(bool closePositions)
    {
        if (!IsConnected || !_durableReady) { return false; }
        HandOverRestoredOrders();
        var native = _exchange.CaptureDurableState();
        if (native.Orders.Count != 0 || Services.Cache.OrdersOpen(Venue).Count != 0
            || closePositions && (native.Positions.Count != 0 || Services.Cache.PositionsOpen(Venue).Count != 0)) { return false; }
        if (closePositions && native.Balances.Any(money => money.Amount != 0m
            && _exchange.Instruments.Values.Any(instrument => Equals(instrument.BaseCurrency, money.Currency))))
        { return false; }
        SaveCheckpoint(); return IsConnected && _durableReady;
    }

    private void CheckDurableAdmission()
    { if (_durable != null && !_durableReady) { throw new IOException("Sandbox durable reconciliation is incomplete."); } }
    protected override void OnDispose() { _durable?.Dispose(); base.OnDispose(); }
}
