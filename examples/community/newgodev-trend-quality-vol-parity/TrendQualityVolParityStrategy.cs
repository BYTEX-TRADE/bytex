using System.Text;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Newgodev.Strategies.TrendQualityVolParity;

public sealed record AssetLegConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }
}

public sealed record TrendQualityVolParityConfig : StrategyConfig
{
    public required Venue Venue { get; init; }

    public required IReadOnlyList<AssetLegConfig> Assets { get; init; }

    public string QuoteCurrency { get; init; } = "USDT";

    public int FastEmaPeriod { get; init; } = 36;

    public int SlowEmaPeriod { get; init; } = 180;

    public int AtrPeriod { get; init; } = 14;

    public int EfficiencyWindow { get; init; } = 30;

    public int MomentumWindow { get; init; } = 90;

    public decimal MinEfficiency { get; init; } = 0.25m;

    public int MaxPositions { get; init; } = 3;

    public decimal TargetBarVolatility { get; init; } = 0.015m;

    public decimal MaxSingleAssetWeight { get; init; } = 0.40m;

    public decimal MaxGrossExposure { get; init; } = 0.90m;

    public decimal RebalanceDeadband { get; init; } = 0.12m;

    public decimal StopAtrMultiple { get; init; } = 5.0m;

    public decimal SoftDrawdownLimit { get; init; } = 0.08m;

    public decimal HardDrawdownLimit { get; init; } = 0.15m;

    public decimal RecoveryDrawdownLimit { get; init; } = 0.05m;

    public decimal DefensiveFloorScale { get; init; } = 0.25m;

    public decimal IncumbentScoreBonus { get; init; } = 1.25m;

    public int CooldownBarsAfterStop { get; init; } = 6;

    public decimal MinOrderNotionalQuote { get; init; } = 25m;

    public decimal FeeReserveRatio { get; init; } = 0.0025m;
}

/// <summary>
/// Multi-asset cross-sectional trend-quality and inverse-volatility risk-parity strategy.
/// Subscribes to multiple synchronized spot bar streams, ranks assets by efficiency-adjusted
/// momentum, sizes positions via inverse-ATR parity with turnover deadbands, maintains
/// monotonic native StopMarket Chandelier trails, enforces a portfolio drawdown brake with
/// hysteresis, and persists full operational state across OnSave/OnLoad checkpoints.
/// </summary>
public sealed class TrendQualityVolParityStrategy : Strategy<TrendQualityVolParityConfig>
{
    private const string StateKey = "trend_quality_vol_parity_state_v1";

    private sealed class AssetState
    {
        public required AssetLegConfig Leg { get; init; }

        public Instrument? Instrument { get; set; }

        public required ExponentialMovingAverage FastEma { get; init; }

        public required ExponentialMovingAverage SlowEma { get; init; }

        public required AverageTrueRange Atr { get; init; }

        public List<decimal> CloseHistory { get; } = new();

        public decimal LastClose { get; set; }

        public decimal? ActiveStopPrice { get; set; }

        public ClientOrderId? ActiveStopOrderId { get; set; }

        public int CooldownBarsRemaining { get; set; }
    }

    private sealed class PersistedState
    {
        public decimal HighWaterMark { get; set; }

        public bool DrawdownBrakeLatched { get; set; }

        public Dictionary<string, PersistedAssetState> Assets { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class PersistedAssetState
    {
        public List<decimal> CloseHistory { get; set; } = new();

        public decimal LastClose { get; set; }

        public decimal? ActiveStopPrice { get; set; }

        public string? ActiveStopOrderId { get; set; }

        public int CooldownBarsRemaining { get; set; }
    }

    private readonly Dictionary<MarketKey, AssetState> _assets = new();
    private readonly List<MarketKey> _orderedKeys = new();
    private readonly HashSet<MarketKey> _seenAtCurrentTimestamp = new();
    private readonly Currency _quoteCurrency;
    private UnixNanos _pendingTimestamp;
    private decimal _highWaterMark;
    private bool _drawdownBrakeLatched;

    public TrendQualityVolParityStrategy(TrendQualityVolParityConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Assets is null || config.Assets.Count == 0)
        {
            throw new ArgumentException("At least one asset leg must be configured.", nameof(config));
        }

        if (config.FastEmaPeriod < 1 || config.SlowEmaPeriod <= config.FastEmaPeriod)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "SlowEmaPeriod must exceed FastEmaPeriod >= 1.");
        }

        if (config.EfficiencyWindow < 2 || config.MomentumWindow < 2 || config.AtrPeriod < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Indicator windows must be positive (>= 2 for efficiency/momentum).");
        }

        if (config.SoftDrawdownLimit < 0m || config.HardDrawdownLimit <= config.SoftDrawdownLimit || config.RecoveryDrawdownLimit > config.SoftDrawdownLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Drawdown limits must satisfy 0 <= Recovery <= Soft < Hard.");
        }

        _quoteCurrency = Currency.FromCode(config.QuoteCurrency);

        foreach (AssetLegConfig leg in config.Assets.OrderBy(a => a.MarketKey.Value, StringComparer.Ordinal))
        {
            AssetState state = new()
            {
                Leg = leg,
                FastEma = new ExponentialMovingAverage(config.FastEmaPeriod),
                SlowEma = new ExponentialMovingAverage(config.SlowEmaPeriod),
                Atr = new AverageTrueRange(config.AtrPeriod),
            };
            _assets.Add(leg.MarketKey, state);
            _orderedKeys.Add(leg.MarketKey);
        }
    }

    internal decimal HighWaterMark => _highWaterMark;

    internal bool DrawdownBrakeLatched => _drawdownBrakeLatched;

    protected override void OnStart()
    {
        int subscribed = 0;
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState state = _assets[key];
            state.Instrument = Cache.Instrument(key);
            if (state.Instrument is null)
            {
                Log.LogError("Instrument {MarketKey} not found in cache; skipping subscription.", key);
                continue;
            }

            RegisterIndicatorForBars(state.Leg.CandleSeries, state.FastEma);
            RegisterIndicatorForBars(state.Leg.CandleSeries, state.SlowEma);
            RegisterIndicatorForBars(state.Leg.CandleSeries, state.Atr);
            SubscribeBars(state.Leg.CandleSeries);
            subscribed++;
        }

        if (subscribed == 0)
        {
            Log.LogError("No configured instruments were found in cache.");
        }
    }

    protected override void OnReset()
    {
        base.OnReset();
        _seenAtCurrentTimestamp.Clear();
        _pendingTimestamp = default;
        _highWaterMark = 0m;
        _drawdownBrakeLatched = false;
        foreach (AssetState state in _assets.Values)
        {
            state.CloseHistory.Clear();
            state.LastClose = 0m;
            state.ActiveStopPrice = null;
            state.ActiveStopOrderId = null;
            state.CooldownBarsRemaining = 0;
        }
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        PersistedState payload = new()
        {
            HighWaterMark = _highWaterMark,
            DrawdownBrakeLatched = _drawdownBrakeLatched,
        };

        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            payload.Assets[key.Value] = new PersistedAssetState
            {
                CloseHistory = new List<decimal>(s.CloseHistory),
                LastClose = s.LastClose,
                ActiveStopPrice = s.ActiveStopPrice,
                ActiveStopOrderId = s.ActiveStopOrderId?.Value,
                CooldownBarsRemaining = s.CooldownBarsRemaining,
            };
        }

        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        return new Dictionary<string, byte[]>(StringComparer.Ordinal) { [StateKey] = bytes };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.TryGetValue(StateKey, out byte[]? bytes) || bytes.Length == 0)
        {
            return;
        }

        PersistedState? restored = JsonSerializer.Deserialize<PersistedState>(bytes);
        if (restored is null)
        {
            return;
        }

        _highWaterMark = restored.HighWaterMark;
        _drawdownBrakeLatched = restored.DrawdownBrakeLatched;

        foreach (MarketKey key in _orderedKeys)
        {
            if (!restored.Assets.TryGetValue(key.Value, out PersistedAssetState? saved))
            {
                continue;
            }

            AssetState asset = _assets[key];
            asset.CloseHistory.Clear();
            asset.CloseHistory.AddRange(saved.CloseHistory);
            asset.LastClose = saved.LastClose;
            asset.ActiveStopPrice = saved.ActiveStopPrice;
            asset.ActiveStopOrderId = string.IsNullOrWhiteSpace(saved.ActiveStopOrderId)
                ? null
                : new ClientOrderId(saved.ActiveStopOrderId);
            asset.CooldownBarsRemaining = saved.CooldownBarsRemaining;
        }
    }

    protected override void OnBar(Bar bar)
    {
        MarketKey key = bar.CandleSeries.MarketKey;
        if (!_assets.TryGetValue(key, out AssetState? state) || state.Instrument is null)
        {
            return;
        }

        if (_seenAtCurrentTimestamp.Count > 0 && bar.EventTime != _pendingTimestamp)
        {
            EvaluatePortfolioStep();
            _seenAtCurrentTimestamp.Clear();
        }

        _pendingTimestamp = bar.EventTime;
        UpdateAssetBarState(state, bar);
        _seenAtCurrentTimestamp.Add(key);

        if (_seenAtCurrentTimestamp.Count == _orderedKeys.Count)
        {
            EvaluatePortfolioStep();
            _seenAtCurrentTimestamp.Clear();
        }
    }

    private void UpdateAssetBarState(AssetState state, Bar bar)
    {
        state.LastClose = bar.Close.Value;
        int maxWindow = Math.Max(Config.EfficiencyWindow, Config.MomentumWindow) + 1;
        state.CloseHistory.Add(bar.Close.Value);
        if (state.CloseHistory.Count > maxWindow)
        {
            state.CloseHistory.RemoveAt(0);
        }

        if (state.CooldownBarsRemaining > 0)
        {
            state.CooldownBarsRemaining--;
        }
    }

    private void EvaluatePortfolioStep()
    {
        Account? account = Portfolio.Account(Config.Venue);
        if (account is null)
        {
            return;
        }

        decimal freeQuote = account.BalanceFree(_quoteCurrency)?.Amount ?? 0m;
        decimal totalQuote = account.BalanceTotal(_quoteCurrency)?.Amount ?? freeQuote;
        decimal holdingsValue = 0m;
        Dictionary<MarketKey, decimal> heldQty = new(_orderedKeys.Count);

        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            decimal qty = Math.Max(0m, Portfolio.NetPosition(key));
            heldQty[key] = qty;
            if (qty > 0m && s.LastClose > 0m)
            {
                holdingsValue += qty * s.LastClose;
            }
        }

        decimal equity = totalQuote + holdingsValue;
        if (equity <= 0m)
        {
            return;
        }

        DrawdownBrakeResult ddResult = PortfolioMath.EvaluateDrawdownBrake(
            equity,
            _highWaterMark,
            _drawdownBrakeLatched,
            Config.SoftDrawdownLimit,
            Config.HardDrawdownLimit,
            Config.RecoveryDrawdownLimit,
            Config.DefensiveFloorScale);

        _highWaterMark = ddResult.HighWaterMark;
        _drawdownBrakeLatched = ddResult.DefensiveMode;

        List<AssetSignalSnapshot> snapshots = new(_orderedKeys.Count);
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            bool hasEnoughCloses = s.CloseHistory.Count > Math.Max(Config.EfficiencyWindow, Config.MomentumWindow);
            bool isReady = s.Instrument is not null
                && s.FastEma.IsInitialized
                && s.SlowEma.IsInitialized
                && s.Atr.IsInitialized
                && hasEnoughCloses;

            decimal er = 0m;
            decimal mom = 0m;
            if (isReady)
            {
                int erStart = s.CloseHistory.Count - (Config.EfficiencyWindow + 1);
                List<decimal> erSlice = s.CloseHistory.GetRange(erStart, Config.EfficiencyWindow + 1);
                er = PortfolioMath.ComputeEfficiencyRatio(erSlice);

                decimal momStartClose = s.CloseHistory[^(Config.MomentumWindow + 1)];
                mom = PortfolioMath.ComputeReturn(momStartClose, s.LastClose);
            }

            snapshots.Add(new AssetSignalSnapshot(
                key,
                isReady,
                heldQty[key] > 0m,
                s.CooldownBarsRemaining > 0,
                s.LastClose,
                s.FastEma.Value,
                s.SlowEma.Value,
                s.Atr.Value,
                er,
                mom));
        }

        Dictionary<MarketKey, decimal> targetWeights = PortfolioMath.ComputeTargetWeights(
            snapshots,
            Config.MaxPositions,
            Config.MinEfficiency,
            Config.TargetBarVolatility,
            Config.MaxSingleAssetWeight,
            Config.MaxGrossExposure,
            ddResult.ExposureScale,
            Config.IncumbentScoreBonus);

        // Pass 1: Exits and trims first so quote cash is released cleanly before fresh entries.
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            if (s.Instrument is null || s.LastClose <= 0m)
            {
                continue;
            }

            decimal qty = heldQty[key];
            decimal currentWeight = qty > 0m ? (qty * s.LastClose) / equity : 0m;
            decimal targetWeight = targetWeights[key];

            if (!PortfolioMath.ShouldRebalance(currentWeight, targetWeight, Config.RebalanceDeadband))
            {
                if (qty > 0m)
                {
                    MaintainChandelierStop(s, qty);
                }

                continue;
            }

            if (targetWeight <= 0m && qty > 0m)
            {
                CancelActiveStop(s);
                CloseAllPositions(key);
                s.ActiveStopPrice = null;
                continue;
            }

            if (targetWeight < currentWeight && qty > 0m)
            {
                decimal desiredQty = (targetWeight * equity) / s.LastClose;
                decimal trimQty = qty - desiredQty;
                Quantity roundedTrim = s.Instrument.MakeQuantity(trimQty, roundDown: true);
                if (IsValidOrderSize(s.Instrument, roundedTrim, s.LastClose))
                {
                    CancelActiveStop(s);
                    MarketOrder sell = OrderFactory.Market(key, OrderSide.Sell, roundedTrim, reduceOnly: true, tags: ["REBALANCE_TRIM"]);
                    SubmitOrder(sell);
                }
                else
                {
                    MaintainChandelierStop(s, qty);
                }
            }
        }

        // Refresh free quote cash after any synchronous fills in backtest / local matching.
        decimal availableQuote = account.BalanceFree(_quoteCurrency)?.Amount ?? freeQuote;

        // Pass 2: Entries and top-ups bounded strictly by available free quote cash minus fee reserve.
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            if (s.Instrument is null || s.LastClose <= 0m || s.CooldownBarsRemaining > 0)
            {
                continue;
            }

            decimal qty = Math.Max(0m, Portfolio.NetPosition(key));
            decimal currentWeight = qty > 0m ? (qty * s.LastClose) / equity : 0m;
            decimal targetWeight = targetWeights[key];

            if (targetWeight <= currentWeight)
            {
                continue;
            }

            if (!PortfolioMath.ShouldRebalance(currentWeight, targetWeight, Config.RebalanceDeadband))
            {
                if (qty > 0m)
                {
                    MaintainChandelierStop(s, qty);
                }

                continue;
            }

            decimal desiredNotional = (targetWeight - currentWeight) * equity;
            decimal spendableQuote = availableQuote / (1m + Config.FeeReserveRatio);
            decimal buyNotional = Math.Min(desiredNotional, spendableQuote);
            if (buyNotional < Config.MinOrderNotionalQuote)
            {
                if (qty > 0m)
                {
                    MaintainChandelierStop(s, qty);
                }

                continue;
            }

            Quantity buyQty = s.Instrument.MakeQuantity(buyNotional / s.LastClose, roundDown: true);
            if (!IsValidOrderSize(s.Instrument, buyQty, s.LastClose))
            {
                continue;
            }

            CancelActiveStop(s);
            MarketOrder buy = OrderFactory.Market(key, OrderSide.Buy, buyQty, tags: [qty > 0m ? "REBALANCE_ADD" : "ENTRY"]);
            SubmitOrder(buy);
            availableQuote = Math.Max(0m, availableQuote - (buyQty.Value * s.LastClose * (1m + Config.FeeReserveRatio)));
        }
    }

    private void MaintainChandelierStop(AssetState s, decimal openQty)
    {
        if (s.Instrument is null || !s.Atr.IsInitialized || openQty <= 0m || s.LastClose <= 0m)
        {
            return;
        }

        decimal ratcheted = PortfolioMath.ComputeRatchetedLongStop(s.ActiveStopPrice, s.LastClose, s.Atr.Value, Config.StopAtrMultiple);
        if (ratcheted <= 0m || ratcheted >= s.LastClose)
        {
            return;
        }

        Price triggerPrice = s.Instrument.MakePrice(ratcheted);
        if (triggerPrice.Value <= 0m || triggerPrice.Value >= s.LastClose)
        {
            return;
        }

        Quantity stopQty = s.Instrument.MakeQuantity(openQty, roundDown: true);
        if (!IsValidOrderSize(s.Instrument, stopQty, triggerPrice.Value))
        {
            return;
        }

        Order? existing = s.ActiveStopOrderId is { } id ? Cache.Order(id) : null;
        if (existing is { IsClosed: false } && !existing.IsPending)
        {
            bool priceImproved = s.ActiveStopPrice is null || triggerPrice.Value > s.ActiveStopPrice.Value;
            bool qtyChanged = existing.LeavesQuantity.Value != stopQty.Value;
            if (priceImproved || qtyChanged)
            {
                s.ActiveStopPrice = triggerPrice.Value;
                ModifyOrder(existing, quantity: qtyChanged ? stopQty : null, triggerPrice: priceImproved ? triggerPrice : null);
            }

            return;
        }

        if (existing is { IsPending: true })
        {
            return;
        }

        // Do not stack a duplicate reduce-only stop while a prior stop cancel is still settling.
        if (Cache.Orders(marketKey: s.Leg.MarketKey, strategyId: StrategyId).Any(o => !o.IsClosed && o.IsReduceOnly))
        {
            return;
        }

        s.ActiveStopPrice = triggerPrice.Value;
        StopMarketOrder stop = OrderFactory.StopMarket(
            s.Leg.MarketKey,
            OrderSide.Sell,
            stopQty,
            triggerPrice,
            reduceOnly: true,
            tags: ["CHANDELIER_STOP"]);
        s.ActiveStopOrderId = stop.ClientOrderId;
        SubmitOrder(stop);
    }

    private void CancelActiveStop(AssetState s)
    {
        if (s.ActiveStopOrderId is not { } stopId)
        {
            return;
        }

        Order? order = Cache.Order(stopId);
        if (order is { IsClosed: false } && order.Status != OrderStatus.PendingCancel)
        {
            CancelOrder(order);
        }

        s.ActiveStopOrderId = null;
    }

    private bool IsValidOrderSize(Instrument instrument, Quantity quantity, decimal referencePrice)
    {
        if (quantity.Value <= 0m)
        {
            return false;
        }

        if (instrument.MinQuantity is { } minQty && quantity.Value < minQty.Value)
        {
            return false;
        }

        decimal notional = quantity.Value * referencePrice;
        if (notional < Config.MinOrderNotionalQuote)
        {
            return false;
        }

        if (instrument.MinNotional is { } minNotional && notional < minNotional.Amount)
        {
            return false;
        }

        return true;
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (!_assets.TryGetValue(e.MarketKey, out AssetState? s))
        {
            return;
        }

        if (s.ActiveStopOrderId is { } stopId && e.ClientOrderId == stopId)
        {
            s.ActiveStopOrderId = null;
            s.ActiveStopPrice = null;
            s.CooldownBarsRemaining = Config.CooldownBarsAfterStop;
            return;
        }

        decimal openQty = Math.Max(0m, Portfolio.NetPosition(e.MarketKey));
        if (openQty > 0m)
        {
            MaintainChandelierStop(s, openQty);
        }
        else
        {
            CancelActiveStop(s);
            s.ActiveStopPrice = null;
        }
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        if (_assets.TryGetValue(e.MarketKey, out AssetState? s) && s.ActiveStopOrderId == e.ClientOrderId)
        {
            s.ActiveStopOrderId = null;
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        if (_assets.TryGetValue(e.MarketKey, out AssetState? s) && s.ActiveStopOrderId == e.ClientOrderId)
        {
            s.ActiveStopOrderId = null;
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (_assets.TryGetValue(e.MarketKey, out AssetState? s))
        {
            CancelActiveStop(s);
            s.ActiveStopPrice = null;
        }
    }

    protected override void OnStop()
    {
        CancelAllOrdersAllInstruments();
        foreach (AssetState s in _assets.Values)
        {
            s.ActiveStopOrderId = null;
        }
    }
}
