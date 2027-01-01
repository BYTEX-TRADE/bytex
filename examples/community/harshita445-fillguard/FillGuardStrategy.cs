using System;
using System.Collections.Generic;
using System.Linq;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Community.FillGuard;

public sealed record FillGuardConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }
    public required CandleSeries CandleSeries { get; init; }
    public int FastPeriod { get; init; } = 10;
    public int SlowPeriod { get; init; } = 30;
    public decimal TradeSize { get; init; } = 0.5m;
    public string Mode { get; init; } = "guard";
    public decimal ThresholdBps { get; init; } = 8m;
    public int BadOrders { get; init; } = 2;
    public int CooldownBars { get; init; } = 120;
    public decimal ProbeFraction { get; init; } = 0.25m;
    public int ControlEvery { get; init; } = 2;
    public int ControlTotalOpportunities { get; init; } = 0;
    public int ControlEntries { get; init; } = 0;
    public int ControlProbes { get; init; } = 0;
    public int ControlSeed { get; init; } = 101;
}

public sealed class FillGuardPlugin : IPlugin
{
    public string Id => "community.fillguard";
    public string Version => "1.0";
    public void Register(IPluginRegistry registry) { }
}

// Order-level, quantity-weighted signed implementation shortfall.
// A missing simulator reference is not a zero-cost observation.
public sealed class EntrySample(decimal reference, decimal requested, bool probe)
{
    private readonly HashSet<TradeId> _seen = new();
    public decimal Reference { get; } = reference > 0 ? reference : throw new ArgumentOutOfRangeException(nameof(reference));
    public decimal Requested { get; } = requested > 0 ? requested : throw new ArgumentOutOfRangeException(nameof(requested));
    public bool Probe { get; } = probe;
    public decimal Quantity { get; private set; }
    public decimal Cost { get; private set; }
    public decimal NativeQuantity { get; private set; }
    public decimal NativeCost { get; private set; }
    public decimal NativeNotional { get; private set; }
    public int Fragments { get; private set; }
    public decimal Bps => Quantity == 0 ? 0 : 10000m * Cost / (Reference * Quantity);
    public bool Complete => Quantity >= Requested;
    public bool Add(TradeId id, decimal qty, decimal price, decimal? native)
    {
        if (qty <= 0 || price <= 0 || !_seen.Add(id)) return false;
        Quantity += qty;
        Cost += qty * (price - Reference);
        Fragments++;
        if (native is > 0)
        {
            NativeQuantity += qty;
            NativeCost += qty * (price - native.Value);
            NativeNotional += qty * native.Value;
        }
        return true;
    }
}

public sealed class GuardState(decimal threshold, int badOrders, int cooldown)
{
    public int ConsecutiveBad { get; private set; }
    public int? ResumeAt { get; private set; }
    public bool IsPaused(int bar) => ResumeAt is int resume && bar < resume;
    public bool NeedsProbe => ResumeAt.HasValue;
    public void Observe(int bar, decimal? bps, bool probe)
    {
        if (probe)
        {
            if (bps.HasValue && bps.Value <= threshold)
            {
                ResumeAt = null;
                ConsecutiveBad = 0;
            }
            else ResumeAt = checked(bar + cooldown);
            return;
        }
        if (!bps.HasValue) return;
        ConsecutiveBad = bps.Value > threshold ? ConsecutiveBad + 1 : 0;
        if (ConsecutiveBad >= badOrders) ResumeAt = checked(bar + cooldown);
    }
}

public sealed class FillGuardStrategy : Strategy<FillGuardConfig>
{
    private readonly ExponentialMovingAverage _fast;
    private readonly ExponentialMovingAverage _slow;
    private GuardState _guard;
    private Instrument? _instrument;
    private readonly Dictionary<ClientOrderId, EntrySample> _entries = new();
    private int _bar, _opportunities, _blocked, _probes, _orders, _exitSignals;
    private bool _wasBullish;
    private bool _ready;
    private bool _stopping;
    private readonly HashSet<int> _matchedEntries = new();
    private readonly HashSet<int> _matchedProbes = new();

    public FillGuardStrategy(FillGuardConfig config) : base(config)
    {
        if (config.FastPeriod < 1 || config.SlowPeriod <= config.FastPeriod ||
            config.TradeSize <= 0 || config.ThresholdBps <= 0 || config.BadOrders < 1 ||
            config.CooldownBars < 1 || config.ProbeFraction <= 0 || config.ProbeFraction > 1 ||
            config.ControlEvery < 1 || config.Mode is not ("guard" or "baseline" or "periodic" or "matched"))
            throw new ArgumentException("Invalid FillGuard configuration.");
        _fast = new(config.FastPeriod);
        _slow = new(config.SlowPeriod);
        _guard = new(config.ThresholdBps, config.BadOrders, config.CooldownBars);
        if (config.Mode == "matched")
        {
            if (config.ControlProbes < 0 || config.ControlEntries < config.ControlProbes ||
                config.ControlTotalOpportunities < config.ControlEntries || config.ControlEntries <= 0)
                throw new ArgumentException("Invalid activity control.");
            int[] slots = Enumerable.Range(1, config.ControlTotalOpportunities).ToArray();
            new Random(config.ControlSeed).Shuffle(slots);
            foreach (int slot in slots.Take(config.ControlEntries)) _matchedEntries.Add(slot);
            foreach (int slot in slots.Take(config.ControlProbes)) _matchedProbes.Add(slot);
        }
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null) throw new InvalidOperationException("FillGuard instrument not found.");
        RegisterIndicatorForBars(Config.CandleSeries, _fast);
        RegisterIndicatorForBars(Config.CandleSeries, _slow);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        _bar++;
        if (_stopping || _instrument is null || !_fast.IsInitialized || !_slow.IsInitialized) return;
        bool bullish = _fast.Value > _slow.Value;
        bool entrySignal = bullish && (!_ready || !_wasBullish);
        _ready = true;
        _wasBullish = bullish;

        // Exit path deliberately precedes the entry filter. Cancel unfilled buys
        // when the trend reverses, then flatten any strategy-owned position.
        var positions = Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId);
        if (!bullish)
        {
            foreach (var id in _entries.Keys.ToArray())
            {
                var order = Cache.Order(id);
                if (order is not null && !order.IsClosed && order.Status != OrderStatus.PendingCancel)
                    CancelOrder(order);
            }
            if (positions.Count > 0 && Cache.OrdersOpen(marketKey: Config.MarketKey,
                strategyId: StrategyId, side: OrderSide.Sell).Count == 0)
            {
                _exitSignals++;
                CloseAllPositions(Config.MarketKey);
            }
            return;
        }
        if (!entrySignal || positions.Count > 0 || _entries.Count > 0 ||
            Cache.OrdersOpen(marketKey: Config.MarketKey, strategyId: StrategyId).Count > 0) return;

        _opportunities++;
        bool guarded = Config.Mode == "guard";
        if ((guarded && _guard.IsPaused(_bar)) ||
            (Config.Mode == "periodic" && (_opportunities - 1) % Config.ControlEvery != 0) || (Config.Mode == "matched" && !_matchedEntries.Contains(_opportunities)))
        {
            _blocked++;
            Log.LogInformation("FG_BLOCK bar={Bar} mode={Mode}", _bar, Config.Mode);
            return;
        }

        bool probe = (guarded && _guard.NeedsProbe) || (Config.Mode == "matched" && _matchedProbes.Contains(_opportunities));
        decimal size = Config.TradeSize * (probe ? Config.ProbeFraction : 1m);
        var qty = _instrument.MakeQuantity(size);
        if (qty.Value <= 0) return;
        var buy = OrderFactory.Market(Config.MarketKey, OrderSide.Buy, qty, tags: [probe ? "FG-PROBE" : "FG-ENTRY"]);
        _entries.Add(buy.ClientOrderId, new EntrySample(bar.Close.Value, qty.Value, probe));
        if (probe) _probes++;
        _orders++;
        SubmitOrder(buy);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (!_entries.TryGetValue(e.ClientOrderId, out var sample) || !e.IsBuy) return;
        if (!sample.Add(e.TradeId, e.LastQty.Value, e.LastPx.Value, e.FillReferencePrice)) return;
        if (sample.Complete || Cache.Order(e.ClientOrderId)?.IsClosed == true) Finish(e.ClientOrderId);
    }

    protected override void OnOrderCanceled(OrderCanceled e) => Finish(e.ClientOrderId);
    protected override void OnOrderRejected(OrderRejected e) => Finish(e.ClientOrderId);
    protected override void OnOrderDenied(OrderDenied e) => Finish(e.ClientOrderId);
    protected override void OnOrderExpired(OrderExpired e) => Finish(e.ClientOrderId);

    private void Finish(ClientOrderId id)
    {
        if (!_entries.Remove(id, out var sample)) return;
        if (Config.Mode == "guard") _guard.Observe(_bar, sample.Quantity > 0 ? sample.Bps : null, sample.Probe);
        Log.LogInformation("FG_ORDER bar={Bar} id={Id} qty={Qty} ref={Ref} cost={Cost} bps={Bps} fragments={Fragments} nativeQty={NativeQty} nativeCost={NativeCost} nativeNotional={NativeNotional} probe={Probe} paused={Paused}",
            _bar, id, sample.Quantity, sample.Reference, sample.Cost, sample.Bps, sample.Fragments,
            sample.NativeQuantity, sample.NativeCost, sample.NativeNotional, sample.Probe, _guard.NeedsProbe);
    }

    protected override void OnStop()
    {
        _stopping = true;
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
        Log.LogInformation("FG_SUMMARY opportunities={Opportunities} entries={Entries} blocked={Blocked} probes={Probes} exits={Exits} pending={Pending}",
            _opportunities, _orders, _blocked, _probes, _exitSignals, _entries.Count);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _guard = new(Config.ThresholdBps, Config.BadOrders, Config.CooldownBars);
        _fast.Reset();
        _slow.Reset();
        _entries.Clear();
        _bar = _opportunities = _blocked = _probes = _orders = _exitSignals = 0;
        _ready = _wasBullish = _stopping = false;
        _instrument = null;
    }
}

