using System.Text;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Newgodev.Strategies.FundingCarryRegime;

public sealed record PerpLegConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }
}

public sealed record FundingCarryRegimeConfig : StrategyConfig
{
    public required Venue Venue { get; init; }

    public required IReadOnlyList<PerpLegConfig> Assets { get; init; }

    public string SettlementCurrency { get; init; } = "USDT";

    public int FastEmaPeriod { get; init; } = 36;

    public int SlowEmaPeriod { get; init; } = 360;

    public int AtrPeriod { get; init; } = 36;

    public int FundingEmaPeriod { get; init; } = 63;

    public int FundingHistoryWindow { get; init; } = 90;

    public int MinFundingSamples { get; init; } = 15;

    public decimal MinFundingSpreadRate { get; init; } = 0.000005m;

    public decimal RankHysteresisRate { get; init; } = 0.000005m;

    public decimal CoreGrossExposure { get; init; } = 1.20m;

    public decimal OverlayGrossExposure { get; init; } = 0.40m;

    public int OverlayTopLegs { get; init; } = 2;

    public decimal BullBreadthThreshold { get; init; } = 1.00m;

    public decimal BearBreadthThreshold { get; init; } = 1.00m;

    public decimal MaxLongFundingRate { get; init; } = 0.00030m;

    public decimal MaxShortNegativeFundingRate { get; init; } = 0.00002m;

    public decimal MaxSingleAssetWeight { get; init; } = 0.65m;

    public decimal MaxGrossExposure { get; init; } = 1.60m;

    public decimal MaxMarginUtilization { get; init; } = 0.85m;

    public decimal Leverage { get; init; } = 2.0m;

    public int RebalanceIntervalBars { get; init; } = 30;

    public decimal RebalanceDeadband { get; init; } = 0.04m;

    public decimal StopAtrMultiple { get; init; } = 0m;

    public decimal SoftDrawdownLimit { get; init; } = 0.14m;

    public decimal HardDrawdownLimit { get; init; } = 0.25m;

    public decimal RecoveryDrawdownLimit { get; init; } = 0.08m;

    public decimal DefensiveFloorScale { get; init; } = 0.55m;

    public int CooldownBarsAfterStop { get; init; } = 18;

    public decimal MinOrderNotionalQuote { get; init; } = 25m;

    public decimal FeeReserveRatio { get; init; } = 0.0010m;
}

/// <summary>
/// Perpetual-native bidirectional strategy combining a dollar-neutral cross-sectional funding-carry
/// core (powered by BYTEX's native SubscribeFundingRates / OnFundingRate stream) with an optional
/// macro universe-breadth regime overlay, price-collared LimitOrder rebalancing at bar close
/// (bounding execution at the bar reference close while paying conservative taker fees), optional bidirectional
/// monotonic reduce-only StopMarket catastrophe trails, smooth drawdown hysteresis, and full
/// OnSave / OnLoad state checkpointing.
/// </summary>
public sealed class FundingCarryRegimeStrategy : Strategy<FundingCarryRegimeConfig>
{
    private const string StateKey = "funding_carry_regime_state_v2";

    private sealed class PerpState
    {
        public required PerpLegConfig Leg { get; init; }

        public Instrument? Instrument { get; set; }

        public required ExponentialMovingAverage FastEma { get; init; }

        public required ExponentialMovingAverage SlowEma { get; init; }

        public required AverageTrueRange Atr { get; init; }

        public List<decimal> FundingHistory { get; } = new();

        public decimal? FundingEma { get; set; }

        public decimal LastFundingRate { get; set; }

        public int FundingUpdateCount { get; set; }

        public decimal LastClose { get; set; }

        public decimal? ActiveStopPrice { get; set; }

        public int ActiveStopDirection { get; set; }

        public ClientOrderId? ActiveStopOrderId { get; set; }

        public ClientOrderId? ActiveRebalanceOrderId { get; set; }

        public int CooldownBarsRemaining { get; set; }
    }

    private sealed class PersistedState
    {
        public decimal HighWaterMark { get; set; }

        public bool DrawdownBrakeLatched { get; set; }

        public int BarStepsElapsed { get; set; }

        public bool PendingRebalanceFollowUp { get; set; }

        public Dictionary<string, PersistedPerpState> Assets { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class PersistedPerpState
    {
        public List<decimal> FundingHistory { get; set; } = new();

        public decimal? FundingEma { get; set; }

        public decimal LastFundingRate { get; set; }

        public int FundingUpdateCount { get; set; }

        public decimal LastClose { get; set; }

        public decimal? ActiveStopPrice { get; set; }

        public int ActiveStopDirection { get; set; }

        public string? ActiveStopOrderId { get; set; }

        public string? ActiveRebalanceOrderId { get; set; }

        public int CooldownBarsRemaining { get; set; }
    }

    private readonly Dictionary<MarketKey, PerpState> _assets = new();
    private readonly List<MarketKey> _orderedKeys = new();
    private readonly HashSet<MarketKey> _seenAtCurrentTimestamp = new();
    private readonly Currency _settlementCurrency;
    private UnixNanos _pendingTimestamp;
    private decimal _highWaterMark;
    private bool _drawdownBrakeLatched;
    private int _barStepsElapsed;
    private bool _pendingRebalanceFollowUp;

    public FundingCarryRegimeStrategy(FundingCarryRegimeConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Assets is null || config.Assets.Count < 2)
        {
            throw new ArgumentException("At least two perpetual legs must be configured for cross-sectional funding carry.", nameof(config));
        }

        if (config.FastEmaPeriod < 1 || config.SlowEmaPeriod <= config.FastEmaPeriod || config.AtrPeriod < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Indicator periods must satisfy 1 <= FastEmaPeriod < SlowEmaPeriod and AtrPeriod >= 1.");
        }

        if (config.FundingEmaPeriod < 1 || config.FundingHistoryWindow < 6 || config.MinFundingSamples < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Funding parameters must satisfy FundingEmaPeriod >= 1, FundingHistoryWindow >= 6, MinFundingSamples >= 1.");
        }

        if (config.CoreGrossExposure < 0m || config.OverlayGrossExposure < 0m || config.MaxGrossExposure <= 0m || config.MaxSingleAssetWeight <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Exposure limits must be non-negative with positive portfolio caps.");
        }

        if (config.RebalanceIntervalBars < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "RebalanceIntervalBars must be >= 1.");
        }

        if (config.SoftDrawdownLimit < 0m || config.HardDrawdownLimit <= config.SoftDrawdownLimit || config.RecoveryDrawdownLimit > config.SoftDrawdownLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Drawdown limits must satisfy 0 <= Recovery <= Soft < Hard.");
        }

        if (config.Leverage <= 0m || config.MaxMarginUtilization <= 0m || config.MaxMarginUtilization > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Leverage must be positive and MaxMarginUtilization must be in (0, 1].");
        }

        _settlementCurrency = Currency.FromCode(config.SettlementCurrency);

        foreach (PerpLegConfig leg in config.Assets.OrderBy(a => a.MarketKey.Value, StringComparer.Ordinal))
        {
            PerpState state = new()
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

    internal int BarStepsElapsed => _barStepsElapsed;

    internal int TotalFundingUpdatesObserved => _assets.Values.Sum(a => a.FundingUpdateCount);

    internal decimal? FundingEmaOf(MarketKey key) => _assets.TryGetValue(key, out PerpState? s) ? s.FundingEma : null;

    protected override void OnStart()
    {
        int subscribed = 0;
        foreach (MarketKey key in _orderedKeys)
        {
            PerpState state = _assets[key];
            state.Instrument = Cache.Instrument(key);
            if (state.Instrument is null)
            {
                Log.LogError("Perpetual instrument {MarketKey} not found in cache; skipping subscription.", key);
                continue;
            }

            RegisterIndicatorForBars(state.Leg.CandleSeries, state.FastEma);
            RegisterIndicatorForBars(state.Leg.CandleSeries, state.SlowEma);
            RegisterIndicatorForBars(state.Leg.CandleSeries, state.Atr);
            SubscribeBars(state.Leg.CandleSeries);
            SubscribeFundingRates(key);
            subscribed++;
        }

        if (subscribed < 2)
        {
            Log.LogError("Fewer than two configured perpetual instruments were found in cache.");
        }
    }

    protected override void OnReset()
    {
        base.OnReset();
        _seenAtCurrentTimestamp.Clear();
        _pendingTimestamp = default;
        _highWaterMark = 0m;
        _drawdownBrakeLatched = false;
        _barStepsElapsed = 0;
        _pendingRebalanceFollowUp = false;
        foreach (PerpState state in _assets.Values)
        {
            state.FundingHistory.Clear();
            state.FundingEma = null;
            state.LastFundingRate = 0m;
            state.FundingUpdateCount = 0;
            state.LastClose = 0m;
            state.ActiveStopPrice = null;
            state.ActiveStopDirection = 0;
            state.ActiveStopOrderId = null;
            state.ActiveRebalanceOrderId = null;
            state.CooldownBarsRemaining = 0;
        }
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        PersistedState payload = new()
        {
            HighWaterMark = _highWaterMark,
            DrawdownBrakeLatched = _drawdownBrakeLatched,
            BarStepsElapsed = _barStepsElapsed,
            PendingRebalanceFollowUp = _pendingRebalanceFollowUp,
        };

        foreach (MarketKey key in _orderedKeys)
        {
            PerpState s = _assets[key];
            payload.Assets[key.Value] = new PersistedPerpState
            {
                FundingHistory = new List<decimal>(s.FundingHistory),
                FundingEma = s.FundingEma,
                LastFundingRate = s.LastFundingRate,
                FundingUpdateCount = s.FundingUpdateCount,
                LastClose = s.LastClose,
                ActiveStopPrice = s.ActiveStopPrice,
                ActiveStopDirection = s.ActiveStopDirection,
                ActiveStopOrderId = s.ActiveStopOrderId?.Value,
                ActiveRebalanceOrderId = s.ActiveRebalanceOrderId?.Value,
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
        _barStepsElapsed = restored.BarStepsElapsed;
        _pendingRebalanceFollowUp = restored.PendingRebalanceFollowUp;

        foreach (MarketKey key in _orderedKeys)
        {
            if (!restored.Assets.TryGetValue(key.Value, out PersistedPerpState? saved))
            {
                continue;
            }

            PerpState asset = _assets[key];
            asset.FundingHistory.Clear();
            asset.FundingHistory.AddRange(saved.FundingHistory);
            asset.FundingEma = saved.FundingEma;
            asset.LastFundingRate = saved.LastFundingRate;
            asset.FundingUpdateCount = saved.FundingUpdateCount;
            asset.LastClose = saved.LastClose;
            asset.ActiveStopPrice = saved.ActiveStopPrice;
            asset.ActiveStopDirection = saved.ActiveStopDirection;
            asset.ActiveStopOrderId = string.IsNullOrWhiteSpace(saved.ActiveStopOrderId)
                ? null
                : new ClientOrderId(saved.ActiveStopOrderId);
            asset.ActiveRebalanceOrderId = string.IsNullOrWhiteSpace(saved.ActiveRebalanceOrderId)
                ? null
                : new ClientOrderId(saved.ActiveRebalanceOrderId);
            asset.CooldownBarsRemaining = saved.CooldownBarsRemaining;
        }
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (!_assets.TryGetValue(update.MarketKey, out PerpState? state))
        {
            return;
        }

        state.LastFundingRate = update.Rate;
        state.FundingEma = FundingCarryMath.UpdateEma(state.FundingEma, update.Rate, Config.FundingEmaPeriod);
        state.FundingHistory.Add(update.Rate);
        if (state.FundingHistory.Count > Config.FundingHistoryWindow)
        {
            state.FundingHistory.RemoveAt(0);
        }

        state.FundingUpdateCount++;
    }

    protected override void OnBar(Bar bar)
    {
        MarketKey key = bar.CandleSeries.MarketKey;
        if (!_assets.TryGetValue(key, out PerpState? state) || state.Instrument is null)
        {
            return;
        }

        if (_seenAtCurrentTimestamp.Count > 0 && bar.EventTime != _pendingTimestamp)
        {
            EvaluatePortfolioStep();
            _seenAtCurrentTimestamp.Clear();
        }

        _pendingTimestamp = bar.EventTime;
        state.LastClose = bar.Close.Value;
        if (state.CooldownBarsRemaining > 0)
        {
            state.CooldownBarsRemaining--;
        }

        _seenAtCurrentTimestamp.Add(key);

        if (_seenAtCurrentTimestamp.Count == _orderedKeys.Count)
        {
            EvaluatePortfolioStep();
            _seenAtCurrentTimestamp.Clear();
        }
    }

    private decimal ComputeMarginEquity(Account account)
    {
        decimal walletBalance = account.BalanceTotal(_settlementCurrency)?.Amount
            ?? account.BalanceFree(_settlementCurrency)?.Amount
            ?? 0m;

        decimal unrealized = 0m;
        foreach (MarketKey key in _orderedKeys)
        {
            PerpState s = _assets[key];
            if (s.Instrument is null || s.LastClose <= 0m)
            {
                continue;
            }

            foreach (Position pos in Cache.PositionsOpen(marketKey: key, strategyId: StrategyId))
            {
                if (pos.SignedQuantity != 0m)
                {
                    unrealized += (s.LastClose - pos.AvgPxOpen) * pos.SignedQuantity * s.Instrument.Multiplier.Value;
                }
            }
        }

        return walletBalance + unrealized;
    }

    private bool HasOpenRebalanceOrders()
    {
        foreach (MarketKey key in _orderedKeys)
        {
            PerpState s = _assets[key];
            if (s.ActiveRebalanceOrderId is { } id)
            {
                Order? o = Cache.Order(id);
                if (o is { IsClosed: false })
                {
                    return true;
                }

                s.ActiveRebalanceOrderId = null;
            }
        }

        return false;
    }

    private void CancelActiveRebalanceOrder(PerpState s)
    {
        if (s.ActiveRebalanceOrderId is not { } orderId)
        {
            return;
        }

        Order? order = Cache.Order(orderId);
        if (order is { IsClosed: false } && order.Status != OrderStatus.PendingCancel)
        {
            CancelOrder(order);
        }

        s.ActiveRebalanceOrderId = null;
    }

    private void EvaluatePortfolioStep()
    {
        Account? account = Portfolio.Account(Config.Venue);
        if (account is null)
        {
            return;
        }

        decimal equity = ComputeMarginEquity(account);
        if (equity <= 0m)
        {
            return;
        }

        DrawdownBrakeResult ddResult = FundingCarryMath.EvaluateDrawdownBrake(
            equity,
            _highWaterMark,
            _drawdownBrakeLatched,
            Config.SoftDrawdownLimit,
            Config.HardDrawdownLimit,
            Config.RecoveryDrawdownLimit,
            Config.DefensiveFloorScale);

        _highWaterMark = ddResult.HighWaterMark;
        _drawdownBrakeLatched = ddResult.DefensiveMode;

        _barStepsElapsed++;
        bool scheduledRebalance = Config.RebalanceIntervalBars <= 1 || (_barStepsElapsed % Config.RebalanceIntervalBars) == 0;
        bool hasStaleLimits = HasOpenRebalanceOrders();
        if (!scheduledRebalance && !_pendingRebalanceFollowUp && !hasStaleLimits)
        {
            foreach (MarketKey key in _orderedKeys)
            {
                decimal posQty = Portfolio.NetPosition(key);
                if (posQty != 0m)
                {
                    MaintainProtectiveStop(_assets[key], posQty);
                }
            }

            return;
        }

        _pendingRebalanceFollowUp = false;

        // Cancel any unfilled passive limit orders from the prior bar so we can cleanly re-quote at fresh close.
        foreach (MarketKey key in _orderedKeys)
        {
            CancelActiveRebalanceOrder(_assets[key]);
        }

        Dictionary<MarketKey, decimal> signedPositions = new(_orderedKeys.Count);
        List<FundingAssetSnapshot> snapshots = new(_orderedKeys.Count);

        foreach (MarketKey key in _orderedKeys)
        {
            PerpState s = _assets[key];
            decimal signedQty = Portfolio.NetPosition(key);
            signedPositions[key] = signedQty;

            bool isReady = s.Instrument is not null
                && s.FastEma.IsInitialized
                && s.SlowEma.IsInitialized
                && s.Atr.IsInitialized
                && s.LastClose > 0m;

            decimal fundingEma = s.FundingEma ?? 0m;
            decimal fundingZ = FundingCarryMath.ComputeFundingZScore(s.FundingHistory, fundingEma);
            int curDir = signedQty > 0m ? 1 : signedQty < 0m ? -1 : 0;

            snapshots.Add(new FundingAssetSnapshot(
                key,
                isReady,
                curDir,
                s.CooldownBarsRemaining > 0,
                s.LastClose,
                s.FastEma.Value,
                s.SlowEma.Value,
                s.Atr.Value,
                fundingEma,
                fundingZ,
                s.FundingUpdateCount));
        }

        Dictionary<MarketKey, decimal> targetWeights = FundingCarryMath.ComputeTargetSignedWeights(
            snapshots,
            Config.MinFundingSamples,
            Config.MinFundingSpreadRate,
            Config.RankHysteresisRate,
            Config.CoreGrossExposure,
            Config.OverlayGrossExposure,
            Config.OverlayTopLegs,
            Config.BullBreadthThreshold,
            Config.BearBreadthThreshold,
            Config.MaxLongFundingRate,
            Config.MaxShortNegativeFundingRate,
            Config.MaxSingleAssetWeight,
            Config.MaxGrossExposure,
            ddResult.ExposureScale);

        // Pass 1: Price-collared LimitOrder closes, flips (flatten first), and trims to release margin first.
        foreach (MarketKey key in _orderedKeys)
        {
            PerpState s = _assets[key];
            if (s.Instrument is null || s.LastClose <= 0m)
            {
                continue;
            }

            decimal signedQty = signedPositions[key];
            decimal currentWeight = (signedQty * s.LastClose) / equity;
            decimal targetWeight = targetWeights[key];

            if (!FundingCarryMath.ShouldRebalance(currentWeight, targetWeight, Config.RebalanceDeadband))
            {
                if (signedQty != 0m)
                {
                    MaintainProtectiveStop(s, signedQty);
                }

                continue;
            }

            bool closingToFlat = signedQty != 0m && targetWeight == 0m;
            bool flippingSide = (signedQty > 0m && targetWeight < 0m) || (signedQty < 0m && targetWeight > 0m);

            if (closingToFlat || flippingSide)
            {
                CancelActiveStop(s);
                Quantity closeQty = s.Instrument.MakeQuantity(Math.Abs(signedQty), roundDown: true);
                if (IsValidOrderSize(s.Instrument, closeQty, s.LastClose))
                {
                    OrderSide closeSide = signedQty > 0m ? OrderSide.Sell : OrderSide.Buy;
                    Price limitPx = s.Instrument.MakePrice(s.LastClose);
                    LimitOrder closeLimit = OrderFactory.Limit(
                        key,
                        closeSide,
                        closeQty,
                        limitPx,
                        TimeInForce.Gtc,
                        reduceOnly: true,
                        tags: [flippingSide ? "CARRY_FLIP_CLOSE" : "CARRY_EXIT"]);
                    s.ActiveRebalanceOrderId = closeLimit.ClientOrderId;
                    SubmitOrder(closeLimit);
                    if (flippingSide)
                    {
                        _pendingRebalanceFollowUp = true;
                    }
                }

                s.ActiveStopPrice = null;
                s.ActiveStopDirection = 0;
                continue;
            }

            bool trimmingSameSide = (signedQty > 0m && targetWeight > 0m && targetWeight < currentWeight)
                || (signedQty < 0m && targetWeight < 0m && Math.Abs(targetWeight) < Math.Abs(currentWeight));

            if (trimmingSameSide)
            {
                decimal desiredAbsQty = (Math.Abs(targetWeight) * equity) / s.LastClose;
                decimal trimQty = Math.Abs(signedQty) - desiredAbsQty;
                Quantity roundedTrim = s.Instrument.MakeQuantity(trimQty, roundDown: true);
                if (IsValidOrderSize(s.Instrument, roundedTrim, s.LastClose))
                {
                    CancelActiveStop(s);
                    OrderSide trimSide = signedQty > 0m ? OrderSide.Sell : OrderSide.Buy;
                    Price limitPx = s.Instrument.MakePrice(s.LastClose);
                    LimitOrder trimLimit = OrderFactory.Limit(
                        key,
                        trimSide,
                        roundedTrim,
                        limitPx,
                        TimeInForce.Gtc,
                        reduceOnly: true,
                        tags: ["CARRY_TRIM"]);
                    s.ActiveRebalanceOrderId = trimLimit.ClientOrderId;
                    SubmitOrder(trimLimit);
                }
                else
                {
                    MaintainProtectiveStop(s, signedQty);
                }
            }
        }

        // Refresh free margin budget after synchronous reductions.
        decimal freeQuote = account.BalanceFree(_settlementCurrency)?.Amount ?? 0m;
        decimal maxAdditionalNotional = Math.Max(0m, freeQuote * Config.MaxMarginUtilization * Config.Leverage);

        // Pass 2: Open new legs and same-side additions via price-collared LimitOrder at bar close.
        foreach (MarketKey key in _orderedKeys)
        {
            PerpState s = _assets[key];
            if (s.Instrument is null || s.LastClose <= 0m || s.CooldownBarsRemaining > 0)
            {
                continue;
            }

            if (s.ActiveRebalanceOrderId is not null)
            {
                continue;
            }

            decimal signedQty = Portfolio.NetPosition(key);
            decimal currentWeight = (signedQty * s.LastClose) / equity;
            decimal targetWeight = targetWeights[key];

            if (targetWeight == 0m)
            {
                continue;
            }

            if ((signedQty > 0m && targetWeight < 0m) || (signedQty < 0m && targetWeight > 0m))
            {
                _pendingRebalanceFollowUp = true;
                continue;
            }

            if (Math.Abs(targetWeight) <= Math.Abs(currentWeight))
            {
                continue;
            }

            if (!FundingCarryMath.ShouldRebalance(currentWeight, targetWeight, Config.RebalanceDeadband))
            {
                if (signedQty != 0m)
                {
                    MaintainProtectiveStop(s, signedQty);
                }

                continue;
            }

            decimal desiredDeltaNotional = (Math.Abs(targetWeight) - Math.Abs(currentWeight)) * equity;
            decimal spendableNotional = maxAdditionalNotional / (1m + Config.FeeReserveRatio);
            decimal addNotional = Math.Min(desiredDeltaNotional, spendableNotional);
            if (addNotional < Config.MinOrderNotionalQuote)
            {
                if (signedQty != 0m)
                {
                    MaintainProtectiveStop(s, signedQty);
                }

                continue;
            }

            Quantity addQty = s.Instrument.MakeQuantity(addNotional / s.LastClose, roundDown: true);
            if (!IsValidOrderSize(s.Instrument, addQty, s.LastClose))
            {
                continue;
            }

            CancelActiveStop(s);
            OrderSide entrySide = targetWeight > 0m ? OrderSide.Buy : OrderSide.Sell;
            string tag = signedQty == 0m
                ? (targetWeight > 0m ? "CARRY_LONG" : "CARRY_SHORT")
                : "CARRY_ADD";
            Price limitPx = s.Instrument.MakePrice(s.LastClose);
            LimitOrder order = OrderFactory.Limit(key, entrySide, addQty, limitPx, TimeInForce.Gtc, tags: [tag]);
            s.ActiveRebalanceOrderId = order.ClientOrderId;
            SubmitOrder(order);

            decimal usedNotional = addQty.Value * s.LastClose * (1m + Config.FeeReserveRatio);
            maxAdditionalNotional = Math.Max(0m, maxAdditionalNotional - usedNotional);
        }
    }

    private void MaintainProtectiveStop(PerpState s, decimal signedQty)
    {
        if (Config.StopAtrMultiple <= 0m || s.Instrument is null || !s.Atr.IsInitialized || signedQty == 0m || s.LastClose <= 0m)
        {
            return;
        }

        bool isLong = signedQty > 0m;
        int direction = isLong ? 1 : -1;
        decimal? priorStop = s.ActiveStopDirection == direction ? s.ActiveStopPrice : null;

        decimal ratcheted = FundingCarryMath.ComputeRatchetedStop(
            isLong,
            priorStop,
            s.LastClose,
            s.Atr.Value,
            Config.StopAtrMultiple);

        if (ratcheted <= 0m || (isLong && ratcheted >= s.LastClose) || (!isLong && ratcheted <= s.LastClose))
        {
            return;
        }

        Price triggerPrice = s.Instrument.MakePrice(ratcheted);
        if (triggerPrice.Value <= 0m || (isLong && triggerPrice.Value >= s.LastClose) || (!isLong && triggerPrice.Value <= s.LastClose))
        {
            return;
        }

        Quantity stopQty = s.Instrument.MakeQuantity(Math.Abs(signedQty), roundDown: true);
        if (!IsValidOrderSize(s.Instrument, stopQty, triggerPrice.Value))
        {
            return;
        }

        Order? existing = s.ActiveStopOrderId is { } id ? Cache.Order(id) : null;
        if (existing is { IsClosed: false } && !existing.IsPending && s.ActiveStopDirection == direction)
        {
            bool priceImproved = priorStop is null
                || (isLong ? triggerPrice.Value > priorStop.Value : triggerPrice.Value < priorStop.Value);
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

        if (Cache.Orders(marketKey: s.Leg.MarketKey, strategyId: StrategyId).Any(o => !o.IsClosed && o.IsReduceOnly))
        {
            return;
        }

        s.ActiveStopPrice = triggerPrice.Value;
        s.ActiveStopDirection = direction;
        StopMarketOrder stop = OrderFactory.StopMarket(
            s.Leg.MarketKey,
            isLong ? OrderSide.Sell : OrderSide.Buy,
            stopQty,
            triggerPrice,
            reduceOnly: true,
            tags: [isLong ? "TRAIL_STOP_LONG" : "TRAIL_STOP_SHORT"]);
        s.ActiveStopOrderId = stop.ClientOrderId;
        SubmitOrder(stop);
    }

    private void CancelActiveStop(PerpState s)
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
        if (!_assets.TryGetValue(e.MarketKey, out PerpState? s))
        {
            return;
        }

        if (s.ActiveRebalanceOrderId is { } rebId && e.ClientOrderId == rebId)
        {
            Order? ord = Cache.Order(rebId);
            if (ord is null || ord.IsClosed)
            {
                s.ActiveRebalanceOrderId = null;
            }
        }

        if (s.ActiveStopOrderId is { } stopId && e.ClientOrderId == stopId)
        {
            s.ActiveStopOrderId = null;
            s.ActiveStopPrice = null;
            s.ActiveStopDirection = 0;
            s.CooldownBarsRemaining = Config.CooldownBarsAfterStop;
            return;
        }

        decimal signedQty = Portfolio.NetPosition(e.MarketKey);
        if (signedQty != 0m)
        {
            MaintainProtectiveStop(s, signedQty);
        }
        else
        {
            CancelActiveStop(s);
            s.ActiveStopPrice = null;
            s.ActiveStopDirection = 0;
        }
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        if (!_assets.TryGetValue(e.MarketKey, out PerpState? s))
        {
            return;
        }

        if (s.ActiveStopOrderId == e.ClientOrderId)
        {
            s.ActiveStopOrderId = null;
        }

        if (s.ActiveRebalanceOrderId == e.ClientOrderId)
        {
            s.ActiveRebalanceOrderId = null;
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        if (!_assets.TryGetValue(e.MarketKey, out PerpState? s))
        {
            return;
        }

        if (s.ActiveStopOrderId == e.ClientOrderId)
        {
            s.ActiveStopOrderId = null;
        }

        if (s.ActiveRebalanceOrderId == e.ClientOrderId)
        {
            s.ActiveRebalanceOrderId = null;
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (_assets.TryGetValue(e.MarketKey, out PerpState? s))
        {
            CancelActiveStop(s);
            s.ActiveStopPrice = null;
            s.ActiveStopDirection = 0;
        }
    }

    protected override void OnStop()
    {
        CancelAllOrdersAllInstruments();
        foreach (PerpState s in _assets.Values)
        {
            s.ActiveStopOrderId = null;
            s.ActiveRebalanceOrderId = null;
            s.ActiveStopDirection = 0;
        }
    }
}
