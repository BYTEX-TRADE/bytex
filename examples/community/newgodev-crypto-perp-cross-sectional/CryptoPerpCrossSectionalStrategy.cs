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
using Microsoft.Extensions.Logging;

namespace Newgodev.Strategies.CryptoPerpCrossSectional;

public sealed record PerpAssetConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }
}

public sealed record CryptoPerpCrossSectionalConfig : StrategyConfig
{
    public required Venue Venue { get; init; }

    public required IReadOnlyList<PerpAssetConfig> Assets { get; init; }

    public string SettlementCurrency { get; init; } = "USDT";

    public int ShortLookbackBars { get; init; } = 42;

    public int MediumLookbackBars { get; init; } = 126;

    public int LongLookbackBars { get; init; } = 252;

    public int VolWindowBars { get; init; } = 60;

    public int LegsPerSide { get; init; } = 2;

    public int FundingEmaPeriod { get; init; } = 21;

    public int FundingHistoryWindow { get; init; } = 60;

    public int MinFundingSamples { get; init; } = 6;

    public decimal FundingPenaltyWeight { get; init; } = 0.25m;

    public decimal MinFundingDispersion { get; init; } = 0.00001m;

    public decimal MaxLongFundingRate { get; init; } = 0.00050m;

    public decimal MaxShortNegativeFundingRate { get; init; } = 0.00030m;

    public decimal ExtremeFundingPenaltyZ { get; init; } = 0.50m;

    public decimal ScoreHysteresis { get; init; } = 0.15m;

    public decimal MinMomentumSpread { get; init; } = 0.25m;

    public decimal TargetGrossExposure { get; init; } = 1.20m;

    public decimal MaxSingleAssetWeight { get; init; } = 0.45m;

    public decimal MaxMarginUtilization { get; init; } = 0.85m;

    public decimal Leverage { get; init; } = 2.0m;

    public int RebalanceIntervalBars { get; init; } = 18;

    public decimal RebalanceDeadband { get; init; } = 0.05m;

    public decimal SoftDrawdownLimit { get; init; } = 0.12m;

    public decimal HardDrawdownLimit { get; init; } = 0.22m;

    public decimal RecoveryDrawdownLimit { get; init; } = 0.06m;

    public decimal DefensiveFloorScale { get; init; } = 0.50m;

    public decimal MinOrderNotionalQuote { get; init; } = 25m;

    public decimal FeeReserveRatio { get; init; } = 0.0010m;
}

/// <summary>
/// Strictly dollar-neutral 4-perpetual cross-sectional relative-momentum and funding-crowding factor strategy.
/// Grounded in Liu, Tsyvinski &amp; Wu (2022, Journal of Finance):
///   - Computes 100% pure-decimal multi-horizon volatility-adjusted log-return momentum (7d / 21d / 42d)
///   - Applies a cross-sectional contrarian funding-crowding penalty via BYTEX's native SubscribeFundingRates stream
///   - Allocates zero-net-beta (sum long == sum short) inverse-volatility balanced Top-K / Bottom-K portfolios
///   - Rebalances on a calm institutional cadence with score hysteresis, weight deadband, smooth drawdown brake,
///     two-pass margin-safe price-collared LimitOrders, and full OnSave/OnLoad state checkpointing.
/// </summary>
public sealed class CryptoPerpCrossSectionalStrategy : Strategy<CryptoPerpCrossSectionalConfig>
{
    private const string StateKey = "crypto_perp_cross_sectional_state_v1";

    private sealed class AssetState
    {
        public required PerpAssetConfig Asset { get; init; }

        public Instrument? Instrument { get; set; }

        public List<decimal> LogPrices { get; } = new();

        public List<decimal> FundingHistory { get; } = new();

        public decimal? FundingEma { get; set; }

        public decimal LastFundingRate { get; set; }

        public int FundingUpdateCount { get; set; }

        public decimal LastClose { get; set; }

        public ClientOrderId? ActiveOrderId { get; set; }
    }

    private sealed class PersistedState
    {
        public decimal HighWaterMark { get; set; }

        public bool DrawdownBrakeLatched { get; set; }

        public int BarStepsElapsed { get; set; }

        public bool PendingRebalanceFollowUp { get; set; }

        public Dictionary<string, PersistedAssetState> Assets { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class PersistedAssetState
    {
        public List<decimal> LogPrices { get; set; } = new();

        public List<decimal> FundingHistory { get; set; } = new();

        public decimal? FundingEma { get; set; }

        public decimal LastFundingRate { get; set; }

        public int FundingUpdateCount { get; set; }

        public decimal LastClose { get; set; }

        public string? ActiveOrderId { get; set; }
    }

    private readonly Dictionary<MarketKey, AssetState> _assets = new();
    private readonly List<MarketKey> _orderedKeys = new();
    private readonly HashSet<MarketKey> _seenAtCurrentTimestamp = new();
    private readonly Currency _settlementCurrency;
    private readonly int _maxLogBuffer;
    private UnixNanos _pendingTimestamp;
    private decimal _highWaterMark;
    private bool _drawdownBrakeLatched;
    private int _barStepsElapsed;
    private bool _pendingRebalanceFollowUp;

    public CryptoPerpCrossSectionalStrategy(CryptoPerpCrossSectionalConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Assets is null || config.Assets.Count < 2)
        {
            throw new ArgumentException("At least two perpetual assets must be configured for cross-sectional factor rotation.", nameof(config));
        }

        if (config.ShortLookbackBars < 1 || config.MediumLookbackBars <= config.ShortLookbackBars || config.LongLookbackBars <= config.MediumLookbackBars)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Lookbacks must satisfy 1 <= Short < Medium < Long.");
        }

        if (config.VolWindowBars < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "VolWindowBars must be >= 2.");
        }

        if (config.LegsPerSide < 1 || (config.LegsPerSide * 2) > config.Assets.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "LegsPerSide must be >= 1 and at most Assets.Count / 2.");
        }

        if (config.FundingEmaPeriod < 1 || config.FundingHistoryWindow < 2 || config.MinFundingSamples < 0 || config.FundingPenaltyWeight < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Funding parameters must be valid and non-negative.");
        }

        if (config.TargetGrossExposure <= 0m || config.MaxSingleAssetWeight <= 0m || config.RebalanceIntervalBars < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Exposure limits and RebalanceIntervalBars must be strictly positive.");
        }

        if (config.Leverage <= 0m || config.MaxMarginUtilization <= 0m || config.MaxMarginUtilization > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Leverage must be positive and MaxMarginUtilization must be in (0, 1].");
        }

        if (config.SoftDrawdownLimit < 0m || config.HardDrawdownLimit <= config.SoftDrawdownLimit || config.RecoveryDrawdownLimit > config.SoftDrawdownLimit || config.DefensiveFloorScale <= 0m || config.DefensiveFloorScale > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Drawdown limits must satisfy 0 <= Recovery <= Soft < Hard and DefensiveFloorScale in (0, 1].");
        }

        _settlementCurrency = Currency.FromCode(config.SettlementCurrency);
        _maxLogBuffer = Math.Max(config.LongLookbackBars, config.VolWindowBars) + 1;

        foreach (PerpAssetConfig asset in config.Assets.OrderBy(a => a.MarketKey.Value, StringComparer.Ordinal))
        {
            if (_assets.ContainsKey(asset.MarketKey))
            {
                throw new ArgumentException($"Duplicate MarketKey '{asset.MarketKey}' in configured assets.", nameof(config));
            }

            _assets.Add(asset.MarketKey, new AssetState { Asset = asset });
            _orderedKeys.Add(asset.MarketKey);
        }
    }

    internal decimal HighWaterMark => _highWaterMark;

    internal bool DrawdownBrakeLatched => _drawdownBrakeLatched;

    internal int BarStepsElapsed => _barStepsElapsed;

    internal int TotalFundingUpdatesObserved => _assets.Values.Sum(a => a.FundingUpdateCount);

    internal decimal? FundingEmaOf(MarketKey key) => _assets.TryGetValue(key, out AssetState? s) ? s.FundingEma : null;

    internal int LogHistoryCountOf(MarketKey key) => _assets.TryGetValue(key, out AssetState? s) ? s.LogPrices.Count : 0;

    protected override void OnStart()
    {
        int subscribed = 0;
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            s.Instrument = Cache.Instrument(key);
            if (s.Instrument is null)
            {
                Log.LogError("Perpetual instrument {MarketKey} not found in cache; skipping subscription.", key);
                continue;
            }

            SubscribeBars(s.Asset.CandleSeries);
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

        foreach (AssetState s in _assets.Values)
        {
            s.LogPrices.Clear();
            s.FundingHistory.Clear();
            s.FundingEma = null;
            s.LastFundingRate = 0m;
            s.FundingUpdateCount = 0;
            s.LastClose = 0m;
            s.ActiveOrderId = null;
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
            AssetState s = _assets[key];
            payload.Assets[key.Value] = new PersistedAssetState
            {
                LogPrices = new List<decimal>(s.LogPrices),
                FundingHistory = new List<decimal>(s.FundingHistory),
                FundingEma = s.FundingEma,
                LastFundingRate = s.LastFundingRate,
                FundingUpdateCount = s.FundingUpdateCount,
                LastClose = s.LastClose,
                ActiveOrderId = s.ActiveOrderId?.Value,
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
            if (!restored.Assets.TryGetValue(key.Value, out PersistedAssetState? saved))
            {
                continue;
            }

            AssetState asset = _assets[key];
            asset.LogPrices.Clear();
            asset.LogPrices.AddRange(saved.LogPrices);
            asset.FundingHistory.Clear();
            asset.FundingHistory.AddRange(saved.FundingHistory);
            asset.FundingEma = saved.FundingEma;
            asset.LastFundingRate = saved.LastFundingRate;
            asset.FundingUpdateCount = saved.FundingUpdateCount;
            asset.LastClose = saved.LastClose;
            asset.ActiveOrderId = string.IsNullOrWhiteSpace(saved.ActiveOrderId)
                ? null
                : new ClientOrderId(saved.ActiveOrderId);
        }
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (!_assets.TryGetValue(update.MarketKey, out AssetState? s))
        {
            return;
        }

        s.LastFundingRate = update.Rate;
        s.FundingEma = CrossSectionalFactorMath.UpdateEma(s.FundingEma, update.Rate, Config.FundingEmaPeriod);
        s.FundingHistory.Add(update.Rate);
        if (s.FundingHistory.Count > Config.FundingHistoryWindow)
        {
            s.FundingHistory.RemoveAt(0);
        }

        s.FundingUpdateCount++;
    }

    protected override void OnBar(Bar bar)
    {
        MarketKey key = bar.CandleSeries.MarketKey;
        if (!_assets.TryGetValue(key, out AssetState? s) || s.Instrument is null)
        {
            return;
        }

        if (_seenAtCurrentTimestamp.Count > 0 && bar.EventTime != _pendingTimestamp)
        {
            EvaluatePortfolioStep();
            _seenAtCurrentTimestamp.Clear();
        }

        _pendingTimestamp = bar.EventTime;
        s.LastClose = bar.Close.Value;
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
            AssetState s = _assets[key];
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

    private bool HasOpenOrders()
    {
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            if (s.ActiveOrderId is { } id)
            {
                Order? o = Cache.Order(id);
                if (o is { IsClosed: false })
                {
                    return true;
                }

                s.ActiveOrderId = null;
            }
        }

        return false;
    }

    private void CancelActiveOrder(AssetState s)
    {
        if (s.ActiveOrderId is not { } orderId)
        {
            return;
        }

        Order? order = Cache.Order(orderId);
        if (order is { IsClosed: false } && order.Status != OrderStatus.PendingCancel)
        {
            CancelOrder(order);
        }

        s.ActiveOrderId = null;
    }

    private void EvaluatePortfolioStep()
    {
        // Always update log-price buffers on every closed bar step before cadence gating.
        foreach (MarketKey key in _orderedKeys)
        {
            if (!_seenAtCurrentTimestamp.Contains(key))
            {
                continue;
            }

            AssetState s = _assets[key];
            if (s.LastClose > 0m)
            {
                s.LogPrices.Add(CrossSectionalFactorMath.ComputeDecimalLn(s.LastClose));
                if (s.LogPrices.Count > _maxLogBuffer)
                {
                    s.LogPrices.RemoveAt(0);
                }
            }
        }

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

        DrawdownBrakeResult ddResult = CrossSectionalFactorMath.EvaluateDrawdownBrake(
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
        bool hasStaleOrders = HasOpenOrders();
        if (!scheduledRebalance && !_pendingRebalanceFollowUp && !hasStaleOrders)
        {
            return;
        }

        _pendingRebalanceFollowUp = false;

        foreach (MarketKey key in _orderedKeys)
        {
            CancelActiveOrder(_assets[key]);
        }

        Dictionary<MarketKey, decimal> signedPositions = new(_orderedKeys.Count);
        List<CrossSectionalAssetSnapshot> snapshots = new(_orderedKeys.Count);

        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            decimal signedQty = Portfolio.NetPosition(key);
            signedPositions[key] = signedQty;

            MomentumStats mom = CrossSectionalFactorMath.ComputeMultiHorizonMomentum(
                s.LogPrices,
                Config.ShortLookbackBars,
                Config.MediumLookbackBars,
                Config.LongLookbackBars,
                Config.VolWindowBars);

            bool isReady = s.Instrument is not null && s.LastClose > 0m && mom.IsValid;
            bool fundingReady = s.FundingUpdateCount >= Config.MinFundingSamples && s.FundingEma.HasValue;
            int curDir = signedQty > 0m ? 1 : signedQty < 0m ? -1 : 0;

            snapshots.Add(new CrossSectionalAssetSnapshot(
                key,
                isReady,
                curDir,
                s.LastClose,
                mom.VolAdjustedScore,
                mom.RealizedVol,
                s.FundingEma ?? 0m,
                fundingReady));
        }

        Dictionary<MarketKey, decimal> targetWeights = CrossSectionalFactorMath.ComputeDollarNeutralWeights(
            snapshots,
            Config.LegsPerSide,
            Config.FundingPenaltyWeight,
            Config.MinFundingDispersion,
            Config.MaxLongFundingRate,
            Config.MaxShortNegativeFundingRate,
            Config.ExtremeFundingPenaltyZ,
            Config.ScoreHysteresis,
            Config.MinMomentumSpread,
            Config.TargetGrossExposure,
            Config.MaxSingleAssetWeight,
            ddResult.ExposureScale);

        // Pass 1: Flatten exits, flatten flips, and execute same-side reductions first to release margin synchronously.
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            if (s.Instrument is null || s.LastClose <= 0m)
            {
                continue;
            }

            decimal signedQty = signedPositions[key];
            if (signedQty == 0m)
            {
                continue;
            }

            decimal currentWeight = (signedQty * s.LastClose) / equity;
            decimal targetWeight = targetWeights[key];

            if (!CrossSectionalFactorMath.ShouldRebalance(currentWeight, targetWeight, Config.RebalanceDeadband))
            {
                continue;
            }

            bool closingToFlat = targetWeight == 0m;
            bool flippingSide = (signedQty > 0m && targetWeight < 0m) || (signedQty < 0m && targetWeight > 0m);

            if (closingToFlat || flippingSide)
            {
                Quantity closeQty = s.Instrument.MakeQuantity(Math.Abs(signedQty), roundDown: true);
                if (IsValidOrderSize(s.Instrument, closeQty, s.LastClose))
                {
                    OrderSide closeSide = signedQty > 0m ? OrderSide.Sell : OrderSide.Buy;
                    Price limitPx = s.Instrument.MakePrice(s.LastClose);
                    LimitOrder closeOrder = OrderFactory.Limit(
                        key,
                        closeSide,
                        closeQty,
                        limitPx,
                        TimeInForce.Gtc,
                        reduceOnly: true,
                        tags: [flippingSide ? "XSEC_FLIP_CLOSE" : "XSEC_EXIT"]);
                    s.ActiveOrderId = closeOrder.ClientOrderId;
                    SubmitOrder(closeOrder);
                    if (flippingSide)
                    {
                        _pendingRebalanceFollowUp = true;
                    }
                }

                continue;
            }

            bool trimmingSameSide = Math.Abs(targetWeight) < Math.Abs(currentWeight);
            if (trimmingSameSide)
            {
                decimal desiredAbsQty = (Math.Abs(targetWeight) * equity) / s.LastClose;
                decimal trimQty = Math.Abs(signedQty) - desiredAbsQty;
                Quantity roundedTrim = s.Instrument.MakeQuantity(trimQty, roundDown: true);
                if (IsValidOrderSize(s.Instrument, roundedTrim, s.LastClose))
                {
                    OrderSide trimSide = signedQty > 0m ? OrderSide.Sell : OrderSide.Buy;
                    Price limitPx = s.Instrument.MakePrice(s.LastClose);
                    LimitOrder trimOrder = OrderFactory.Limit(
                        key,
                        trimSide,
                        roundedTrim,
                        limitPx,
                        TimeInForce.Gtc,
                        reduceOnly: true,
                        tags: ["XSEC_TRIM"]);
                    s.ActiveOrderId = trimOrder.ClientOrderId;
                    SubmitOrder(trimOrder);
                }
            }
        }

        // Refresh free margin after synchronous Pass-1 reductions.
        decimal freeQuote = account.BalanceFree(_settlementCurrency)?.Amount ?? 0m;
        decimal maxAdditionalNotional = Math.Max(0m, freeQuote * Config.MaxMarginUtilization * Config.Leverage);

        // Pass 2: Open new factor legs and same-side additions via price-collared LimitOrder at bar close.
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            if (s.Instrument is null || s.LastClose <= 0m || s.ActiveOrderId is not null)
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

            if (!CrossSectionalFactorMath.ShouldRebalance(currentWeight, targetWeight, Config.RebalanceDeadband))
            {
                continue;
            }

            decimal desiredDeltaNotional = (Math.Abs(targetWeight) - Math.Abs(currentWeight)) * equity;
            decimal spendableNotional = maxAdditionalNotional / (1m + Config.FeeReserveRatio);
            decimal addNotional = Math.Min(desiredDeltaNotional, spendableNotional);
            if (addNotional < Config.MinOrderNotionalQuote)
            {
                continue;
            }

            Quantity addQty = s.Instrument.MakeQuantity(addNotional / s.LastClose, roundDown: true);
            if (!IsValidOrderSize(s.Instrument, addQty, s.LastClose))
            {
                continue;
            }

            OrderSide entrySide = targetWeight > 0m ? OrderSide.Buy : OrderSide.Sell;
            string tag = signedQty == 0m
                ? (targetWeight > 0m ? "XSEC_LONG" : "XSEC_SHORT")
                : "XSEC_ADD";
            LimitOrder order = OrderFactory.Limit(
                key,
                entrySide,
                addQty,
                s.Instrument.MakePrice(s.LastClose),
                TimeInForce.Gtc,
                tags: [tag]);
            s.ActiveOrderId = order.ClientOrderId;
            SubmitOrder(order);

            decimal usedNotional = addQty.Value * s.LastClose * (1m + Config.FeeReserveRatio);
            maxAdditionalNotional = Math.Max(0m, maxAdditionalNotional - usedNotional);
        }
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
        if (_assets.TryGetValue(e.MarketKey, out AssetState? s) && s.ActiveOrderId == e.ClientOrderId)
        {
            Order? ord = Cache.Order(e.ClientOrderId);
            if (ord is null || ord.IsClosed)
            {
                s.ActiveOrderId = null;
            }
        }
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        if (_assets.TryGetValue(e.MarketKey, out AssetState? s) && s.ActiveOrderId == e.ClientOrderId)
        {
            s.ActiveOrderId = null;
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        if (_assets.TryGetValue(e.MarketKey, out AssetState? s) && s.ActiveOrderId == e.ClientOrderId)
        {
            s.ActiveOrderId = null;
        }
    }

    protected override void OnStop()
    {
        CancelAllOrdersAllInstruments();
        foreach (AssetState s in _assets.Values)
        {
            s.ActiveOrderId = null;
        }
    }
}
