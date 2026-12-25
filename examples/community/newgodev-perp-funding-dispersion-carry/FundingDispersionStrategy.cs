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

namespace Newgodev.Strategies.FundingDispersionCarry;

/// <summary>
/// Strictly dollar-neutral 20-perpetual cross-sectional funding-dispersion carry strategy with:
///   - Real 8h Binance USD-M funding-rate two-horizon EWMA carry forecasts (fast 3d + slow 9d)
///   - 4h ATR-normalized liquidation-climax wick veto blocking new entries against squeeze/waterfall bars
///   - Cross-sectional dispersion fee-hurdle cash-hold gate when funding compresses
///   - Inverse-volatility capped weighting maintaining exact zero net dollar exposure
///   - Two-stage execution: PostOnly maker limit orders at rebalance bar T followed by bar T+1 cancel and
///     two-pass margin-safe market sweep for any unfilled residual (with pure MarketTaker ablation switch)
///   - Smooth drawdown brake with hysteresis recovery and full OnSave/OnLoad state persistence.
/// </summary>
public sealed class FundingDispersionStrategy : Strategy<FundingDispersionConfig>
{
    private const string StateKey = "funding_dispersion_carry_state_v1";

    private sealed class AssetState
    {
        public required PerpAssetConfig Asset { get; init; }

        public Instrument? Instrument { get; set; }

        public List<decimal> Closes { get; } = new();

        public decimal? FastFundingEma { get; set; }

        public decimal? SlowFundingEma { get; set; }

        public decimal LastFundingRate { get; set; }

        public int FundingUpdateCount { get; set; }

        public decimal? Atr { get; set; }

        public decimal? PreviousClose { get; set; }

        public decimal LastOpen { get; set; }

        public decimal LastHigh { get; set; }

        public decimal LastLow { get; set; }

        public decimal LastClose { get; set; }

        public int LongVetoRemainingBars { get; set; }

        public int ShortVetoRemainingBars { get; set; }

        public ClientOrderId? ActiveOrderId { get; set; }
    }

    private sealed class PersistedState
    {
        public decimal HighWaterMark { get; set; }

        public bool DrawdownBrakeLatched { get; set; }

        public int BarStepsElapsed { get; set; }

        public int RebalanceStepIndex { get; set; }

        public bool PassiveStagePending { get; set; }

        public bool PendingFollowUpSweep { get; set; }

        public int MakerFillCount { get; set; }

        public int TakerFillCount { get; set; }

        public int WickVetoTriggeredCount { get; set; }

        public int CashHoldRebalanceCount { get; set; }

        public int RejectedOrderCount { get; set; }

        public Dictionary<string, decimal> PendingTargetWeights { get; set; } = new(StringComparer.Ordinal);

        public Dictionary<string, PersistedAssetState> Assets { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class PersistedAssetState
    {
        public List<decimal> Closes { get; set; } = new();

        public decimal? FastFundingEma { get; set; }

        public decimal? SlowFundingEma { get; set; }

        public decimal LastFundingRate { get; set; }

        public int FundingUpdateCount { get; set; }

        public decimal? Atr { get; set; }

        public decimal? PreviousClose { get; set; }

        public decimal LastOpen { get; set; }

        public decimal LastHigh { get; set; }

        public decimal LastLow { get; set; }

        public decimal LastClose { get; set; }

        public int LongVetoRemainingBars { get; set; }

        public int ShortVetoRemainingBars { get; set; }

        public string? ActiveOrderId { get; set; }
    }

    private readonly Dictionary<MarketKey, AssetState> _assets = new();
    private readonly List<MarketKey> _orderedKeys = new();
    private readonly HashSet<MarketKey> _seenAtCurrentTimestamp = new();
    private readonly Dictionary<MarketKey, decimal> _pendingTargetWeights = new();
    private readonly Currency _settlementCurrency;
    private readonly int _maxCloseBuffer;
    private readonly int _warmupBars;
    private readonly bool _usePassiveExecution;

    private UnixNanos _pendingTimestamp;
    private decimal _highWaterMark;
    private bool _drawdownBrakeLatched;
    private int _barStepsElapsed;
    private int _rebalanceStepIndex;
    private bool _passiveStagePending;
    private bool _pendingFollowUpSweep;
    private int _makerFillCount;
    private int _takerFillCount;
    private int _wickVetoTriggeredCount;
    private int _cashHoldRebalanceCount;
    private int _rejectedOrderCount;

    public FundingDispersionStrategy(FundingDispersionConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (config.Assets is null || config.Assets.Count < 4)
        {
            throw new ArgumentException("At least four perpetual assets must be configured for cross-sectional funding dispersion.", nameof(config));
        }

        if (config.FastFundingEmaPeriods < 1 || config.SlowFundingEmaPeriods < config.FastFundingEmaPeriods)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Funding EMA periods must satisfy 1 <= Fast <= Slow.");
        }

        if (config.FastFundingWeight < 0m || config.FastFundingWeight > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "FastFundingWeight must be in [0, 1].");
        }

        if (config.MinFundingSamples < 1 || config.VolWindowBars < 2 || config.AtrPeriod < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "MinFundingSamples >= 1, VolWindowBars >= 2, and AtrPeriod >= 1 are required.");
        }

        if (config.WickRangeAtrMult <= 0m || config.WickDominanceRatio <= 0m || config.WickDominanceRatio > 1m || config.ClimaxBodyRatio <= 0m || config.ClimaxBodyRatio > 1m || config.VetoCooldownBars < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Wick veto parameters must be strictly positive with ratios in (0, 1].");
        }

        if (config.LegsPerSide < 1 || (config.LegsPerSide * 2) > config.Assets.Count || config.MinActiveLegsPerSide < 1 || config.MinActiveLegsPerSide > config.LegsPerSide)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "LegsPerSide and MinActiveLegsPerSide must satisfy 1 <= MinActive <= LegsPerSide <= Assets.Count / 2.");
        }

        if (config.MinFundingSpread8h < 0m || config.CarryHysteresis8h < 0m || config.MinRealizedVolFloor <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Spread hurdle and hysteresis must be non-negative and MinRealizedVolFloor > 0.");
        }

        if (config.TargetGrossExposure <= 0m || config.MaxSingleAssetWeight <= 0m || config.Leverage <= 0m || config.MaxMarginUtilization <= 0m || config.MaxMarginUtilization > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Exposure and margin parameters must be positive with MaxMarginUtilization in (0, 1].");
        }

        if (config.RebalanceIntervalBars < 1 || config.RebalancePhaseOffsetBars < 0 || config.RebalancePhaseOffsetBars >= config.RebalanceIntervalBars)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "RebalanceIntervalBars >= 1 and 0 <= RebalancePhaseOffsetBars < RebalanceIntervalBars are required.");
        }

        if (config.RebalanceDeadband < 0m || config.PassiveOffsetBps < 0m || config.MinOrderNotionalQuote <= 0m || config.FeeReserveRatio < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Deadband, passive offset, notional floor, and fee reserve must be valid.");
        }

        if (config.SoftDrawdownLimit < 0m || config.HardDrawdownLimit <= config.SoftDrawdownLimit || config.RecoveryDrawdownLimit > config.SoftDrawdownLimit || config.DefensiveFloorScale <= 0m || config.DefensiveFloorScale > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Drawdown limits must satisfy 0 <= Recovery <= Soft < Hard and DefensiveFloorScale in (0, 1].");
        }

        if (string.Equals(config.ExecutionMode, ExecutionModes.PassiveLimitWithFallback, StringComparison.OrdinalIgnoreCase))
        {
            _usePassiveExecution = true;
        }
        else if (string.Equals(config.ExecutionMode, ExecutionModes.MarketTaker, StringComparison.OrdinalIgnoreCase))
        {
            _usePassiveExecution = false;
        }
        else
        {
            throw new ArgumentException($"Unsupported ExecutionMode '{config.ExecutionMode}'. Expected '{ExecutionModes.PassiveLimitWithFallback}' or '{ExecutionModes.MarketTaker}'.", nameof(config));
        }

        _settlementCurrency = Currency.FromCode(config.SettlementCurrency);
        _maxCloseBuffer = config.VolWindowBars + 2;
        _warmupBars = Math.Max(config.VolWindowBars + 1, config.AtrPeriod + 1);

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

    internal int RebalanceStepIndex => _rebalanceStepIndex;

    internal bool PassiveStagePending => _passiveStagePending;

    internal int MakerFillCount => _makerFillCount;

    internal int TakerFillCount => _takerFillCount;

    internal int WickVetoTriggeredCount => _wickVetoTriggeredCount;

    internal int CashHoldRebalanceCount => _cashHoldRebalanceCount;

    internal int RejectedOrderCount => _rejectedOrderCount;

    internal int TotalFundingUpdatesObserved => _assets.Values.Sum(a => a.FundingUpdateCount);

    internal decimal? FastFundingEmaOf(MarketKey key) => _assets.TryGetValue(key, out AssetState? s) ? s.FastFundingEma : null;

    internal decimal? SlowFundingEmaOf(MarketKey key) => _assets.TryGetValue(key, out AssetState? s) ? s.SlowFundingEma : null;

    internal int CloseHistoryCountOf(MarketKey key) => _assets.TryGetValue(key, out AssetState? s) ? s.Closes.Count : 0;

    internal int LongVetoBarsOf(MarketKey key) => _assets.TryGetValue(key, out AssetState? s) ? s.LongVetoRemainingBars : 0;

    internal int ShortVetoBarsOf(MarketKey key) => _assets.TryGetValue(key, out AssetState? s) ? s.ShortVetoRemainingBars : 0;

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

        if (subscribed < (Config.MinActiveLegsPerSide * 2))
        {
            Log.LogError("Only {Count} perpetual instruments found in cache; minimum required is {Min}.", subscribed, Config.MinActiveLegsPerSide * 2);
        }
    }

    protected override void OnReset()
    {
        base.OnReset();
        _seenAtCurrentTimestamp.Clear();
        _pendingTargetWeights.Clear();
        _pendingTimestamp = default;
        _highWaterMark = 0m;
        _drawdownBrakeLatched = false;
        _barStepsElapsed = 0;
        _rebalanceStepIndex = 0;
        _passiveStagePending = false;
        _pendingFollowUpSweep = false;
        _makerFillCount = 0;
        _takerFillCount = 0;
        _wickVetoTriggeredCount = 0;
        _cashHoldRebalanceCount = 0;
        _rejectedOrderCount = 0;

        foreach (AssetState s in _assets.Values)
        {
            s.Closes.Clear();
            s.FastFundingEma = null;
            s.SlowFundingEma = null;
            s.LastFundingRate = 0m;
            s.FundingUpdateCount = 0;
            s.Atr = null;
            s.PreviousClose = null;
            s.LastOpen = 0m;
            s.LastHigh = 0m;
            s.LastLow = 0m;
            s.LastClose = 0m;
            s.LongVetoRemainingBars = 0;
            s.ShortVetoRemainingBars = 0;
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
            RebalanceStepIndex = _rebalanceStepIndex,
            PassiveStagePending = _passiveStagePending,
            PendingFollowUpSweep = _pendingFollowUpSweep,
            MakerFillCount = _makerFillCount,
            TakerFillCount = _takerFillCount,
            WickVetoTriggeredCount = _wickVetoTriggeredCount,
            CashHoldRebalanceCount = _cashHoldRebalanceCount,
            RejectedOrderCount = _rejectedOrderCount,
        };

        foreach (KeyValuePair<MarketKey, decimal> kv in _pendingTargetWeights)
        {
            payload.PendingTargetWeights[kv.Key.Value] = kv.Value;
        }

        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            payload.Assets[key.Value] = new PersistedAssetState
            {
                Closes = new List<decimal>(s.Closes),
                FastFundingEma = s.FastFundingEma,
                SlowFundingEma = s.SlowFundingEma,
                LastFundingRate = s.LastFundingRate,
                FundingUpdateCount = s.FundingUpdateCount,
                Atr = s.Atr,
                PreviousClose = s.PreviousClose,
                LastOpen = s.LastOpen,
                LastHigh = s.LastHigh,
                LastLow = s.LastLow,
                LastClose = s.LastClose,
                LongVetoRemainingBars = s.LongVetoRemainingBars,
                ShortVetoRemainingBars = s.ShortVetoRemainingBars,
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
        _rebalanceStepIndex = restored.RebalanceStepIndex;
        _passiveStagePending = restored.PassiveStagePending;
        _pendingFollowUpSweep = restored.PendingFollowUpSweep;
        _makerFillCount = restored.MakerFillCount;
        _takerFillCount = restored.TakerFillCount;
        _wickVetoTriggeredCount = restored.WickVetoTriggeredCount;
        _cashHoldRebalanceCount = restored.CashHoldRebalanceCount;
        _rejectedOrderCount = restored.RejectedOrderCount;

        _pendingTargetWeights.Clear();
        foreach (KeyValuePair<string, decimal> kv in restored.PendingTargetWeights)
        {
            MarketKey key = MarketKey.Parse(kv.Key);
            if (_assets.ContainsKey(key))
            {
                _pendingTargetWeights[key] = kv.Value;
            }
        }

        foreach (MarketKey key in _orderedKeys)
        {
            if (!restored.Assets.TryGetValue(key.Value, out PersistedAssetState? saved))
            {
                continue;
            }

            AssetState asset = _assets[key];
            asset.Closes.Clear();
            asset.Closes.AddRange(saved.Closes);
            asset.FastFundingEma = saved.FastFundingEma;
            asset.SlowFundingEma = saved.SlowFundingEma;
            asset.LastFundingRate = saved.LastFundingRate;
            asset.FundingUpdateCount = saved.FundingUpdateCount;
            asset.Atr = saved.Atr;
            asset.PreviousClose = saved.PreviousClose;
            asset.LastOpen = saved.LastOpen;
            asset.LastHigh = saved.LastHigh;
            asset.LastLow = saved.LastLow;
            asset.LastClose = saved.LastClose;
            asset.LongVetoRemainingBars = saved.LongVetoRemainingBars;
            asset.ShortVetoRemainingBars = saved.ShortVetoRemainingBars;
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
        s.FastFundingEma = FundingDispersionMath.UpdateEma(s.FastFundingEma, update.Rate, Config.FastFundingEmaPeriods);
        s.SlowFundingEma = FundingDispersionMath.UpdateEma(s.SlowFundingEma, update.Rate, Config.SlowFundingEmaPeriods);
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
        s.LastOpen = bar.Open.Value;
        s.LastHigh = bar.High.Value;
        s.LastLow = bar.Low.Value;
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

    private bool CancelActiveOrderAndCheckClosed(AssetState s)
    {
        if (s.ActiveOrderId is not { } orderId)
        {
            return true;
        }

        Order? order = Cache.Order(orderId);
        if (order is { IsClosed: false } && order.Status != OrderStatus.PendingCancel)
        {
            CancelOrder(order);
        }

        Order? refreshed = Cache.Order(orderId);
        if (refreshed is null || refreshed.IsClosed)
        {
            s.ActiveOrderId = null;
            return true;
        }

        return false;
    }

    private void UpdatePerBarIndicators()
    {
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            if (s.LongVetoRemainingBars > 0)
            {
                s.LongVetoRemainingBars--;
            }

            if (s.ShortVetoRemainingBars > 0)
            {
                s.ShortVetoRemainingBars--;
            }

            if (!_seenAtCurrentTimestamp.Contains(key) || s.LastClose <= 0m)
            {
                continue;
            }

            decimal? prevAtr = s.Atr;
            if (Config.EnableWickVeto && prevAtr.HasValue && prevAtr.Value > 0m)
            {
                WickClimaxSignal climax = FundingDispersionMath.ClassifyWickClimax(
                    s.LastOpen,
                    s.LastHigh,
                    s.LastLow,
                    s.LastClose,
                    prevAtr.Value,
                    Config.WickRangeAtrMult,
                    Config.WickDominanceRatio,
                    Config.ClimaxBodyRatio);

                if (climax.VetoNewLong)
                {
                    s.LongVetoRemainingBars = Config.VetoCooldownBars;
                    _wickVetoTriggeredCount++;
                }

                if (climax.VetoNewShort)
                {
                    s.ShortVetoRemainingBars = Config.VetoCooldownBars;
                    _wickVetoTriggeredCount++;
                }
            }

            s.Atr = FundingDispersionMath.UpdateAtr(s.Atr, s.LastHigh, s.LastLow, s.PreviousClose, Config.AtrPeriod);
            s.PreviousClose = s.LastClose;

            s.Closes.Add(s.LastClose);
            if (s.Closes.Count > _maxCloseBuffer)
            {
                s.Closes.RemoveAt(0);
            }
        }
    }

    private void EvaluatePortfolioStep()
    {
        UpdatePerBarIndicators();
        _barStepsElapsed++;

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

        DrawdownBrakeResult ddResult = FundingDispersionMath.EvaluateDrawdownBrake(
            equity,
            _highWaterMark,
            _drawdownBrakeLatched,
            Config.SoftDrawdownLimit,
            Config.HardDrawdownLimit,
            Config.RecoveryDrawdownLimit,
            Config.DefensiveFloorScale);

        _highWaterMark = ddResult.HighWaterMark;
        _drawdownBrakeLatched = ddResult.DefensiveMode;

        // Stage 2 (bar T+1): Cancel unfilled passive PostOnly orders and sweep any residual via Market fallback.
        if (_passiveStagePending)
        {
            _passiveStagePending = false;
            bool allCancelsClosed = true;
            foreach (MarketKey key in _orderedKeys)
            {
                if (!CancelActiveOrderAndCheckClosed(_assets[key]))
                {
                    allCancelsClosed = false;
                }
            }

            if (!allCancelsClosed)
            {
                _pendingFollowUpSweep = true;
                return;
            }

            ExecuteTargetWeightsMarketSweep(account, equity, _pendingTargetWeights, tagPrefix: "FDC_FALLBACK");
            if (!_pendingFollowUpSweep)
            {
                _pendingTargetWeights.Clear();
            }

            return;
        }

        // Deferred follow-up sweep (only if an earlier flip close or async cancel needed a next-bar follow-through).
        if (_pendingFollowUpSweep)
        {
            _pendingFollowUpSweep = false;
            foreach (MarketKey key in _orderedKeys)
            {
                CancelActiveOrderAndCheckClosed(_assets[key]);
            }

            if (_pendingTargetWeights.Count > 0)
            {
                ExecuteTargetWeightsMarketSweep(account, equity, _pendingTargetWeights, tagPrefix: "FDC_FOLLOWUP");
                if (!_pendingFollowUpSweep)
                {
                    _pendingTargetWeights.Clear();
                }
            }

            return;
        }

        bool scheduledRebalance = FundingDispersionMath.IsScheduledRebalanceStep(
            _barStepsElapsed,
            _warmupBars,
            Config.RebalanceIntervalBars,
            Config.RebalancePhaseOffsetBars);

        if (!scheduledRebalance)
        {
            return;
        }

        foreach (MarketKey key in _orderedKeys)
        {
            CancelActiveOrderAndCheckClosed(_assets[key]);
        }

        List<FundingAssetSnapshot> snapshots = new(_orderedKeys.Count);
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            decimal signedQty = Portfolio.NetPosition(key);
            int curDir = signedQty > 0m ? 1 : signedQty < 0m ? -1 : 0;
            decimal realizedVol = FundingDispersionMath.ComputeRealizedVolatility(s.Closes, Config.VolWindowBars);
            bool isReady = s.Instrument is not null && s.LastClose > 0m && realizedVol > 0m;
            bool fundingReady = s.FundingUpdateCount >= Config.MinFundingSamples
                && s.FastFundingEma.HasValue
                && s.SlowFundingEma.HasValue;

            decimal expectedFunding = fundingReady
                ? FundingDispersionMath.ComputeBlendedFunding(s.FastFundingEma!.Value, s.SlowFundingEma!.Value, Config.FastFundingWeight)
                : 0m;

            snapshots.Add(new FundingAssetSnapshot(
                key,
                isReady,
                fundingReady,
                curDir,
                s.LastClose,
                expectedFunding,
                realizedVol,
                Config.EnableWickVeto && s.LongVetoRemainingBars > 0,
                Config.EnableWickVeto && s.ShortVetoRemainingBars > 0));
        }

        WeightAllocationResult allocation = FundingDispersionMath.ComputeDollarNeutralFundingWeights(
            snapshots,
            Config.UseFundingSignal,
            Config.LegsPerSide,
            Config.MinActiveLegsPerSide,
            Config.MinFundingSpread8h,
            Config.CarryHysteresis8h,
            Config.TargetGrossExposure,
            Config.MaxSingleAssetWeight,
            Config.MinRealizedVolFloor,
            ddResult.ExposureScale,
            Config.PermutationSeed,
            _rebalanceStepIndex);

        _rebalanceStepIndex++;
        if (!allocation.PassedDispersionHurdle)
        {
            _cashHoldRebalanceCount++;
        }

        _pendingTargetWeights.Clear();
        foreach (KeyValuePair<MarketKey, decimal> kv in allocation.Weights)
        {
            _pendingTargetWeights[kv.Key] = kv.Value;
        }

        if (_usePassiveExecution)
        {
            bool anyActionNeeded = ExecuteTargetWeightsPassiveStage(account, equity, allocation.Weights);
            if (anyActionNeeded)
            {
                _passiveStagePending = true;
            }
            else
            {
                _pendingTargetWeights.Clear();
            }
        }
        else
        {
            ExecuteTargetWeightsMarketSweep(account, equity, allocation.Weights, tagPrefix: "FDC_MKT");
            if (!_pendingFollowUpSweep)
            {
                _pendingTargetWeights.Clear();
            }
        }
    }

    private bool ExecuteTargetWeightsPassiveStage(
        Account account,
        decimal equity,
        IReadOnlyDictionary<MarketKey, decimal> targetWeights)
    {
        bool anyActionRequired = false;

        // Pass 1: Passive PostOnly exits, flip closes, and same-side reductions (reduceOnly: true).
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            if (s.Instrument is null || s.LastClose <= 0m)
            {
                continue;
            }

            decimal signedQty = Portfolio.NetPosition(key);
            if (signedQty == 0m)
            {
                continue;
            }

            decimal currentWeight = (signedQty * s.LastClose) / equity;
            decimal targetWeight = targetWeights.TryGetValue(key, out decimal tw) ? tw : 0m;
            if (!FundingDispersionMath.ShouldRebalance(currentWeight, targetWeight, Config.RebalanceDeadband))
            {
                continue;
            }

            bool closingToFlat = targetWeight == 0m;
            bool flippingSide = (signedQty > 0m && targetWeight < 0m) || (signedQty < 0m && targetWeight > 0m);

            if (closingToFlat || flippingSide)
            {
                Quantity closeQty = s.Instrument.MakeQuantity(Math.Abs(signedQty), roundDown: true);
                if (IsValidOrderSize(s.Instrument, closeQty, s.LastClose, isReduceOnlyClose: true))
                {
                    OrderSide closeSide = signedQty > 0m ? OrderSide.Sell : OrderSide.Buy;
                    Price passivePx = FundingDispersionMath.ComputePassiveLimitPrice(s.Instrument, closeSide, s.LastClose, Config.PassiveOffsetBps);
                    LimitOrder order = OrderFactory.Limit(
                        key,
                        closeSide,
                        closeQty,
                        passivePx,
                        TimeInForce.Gtc,
                        postOnly: true,
                        reduceOnly: true,
                        tags: [flippingSide ? "FDC_PASSIVE_FLIP_CLOSE" : "FDC_PASSIVE_EXIT"]);
                    s.ActiveOrderId = order.ClientOrderId;
                    SubmitOrder(order);
                    anyActionRequired = true;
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
                    Price passivePx = FundingDispersionMath.ComputePassiveLimitPrice(s.Instrument, trimSide, s.LastClose, Config.PassiveOffsetBps);
                    LimitOrder order = OrderFactory.Limit(
                        key,
                        trimSide,
                        roundedTrim,
                        passivePx,
                        TimeInForce.Gtc,
                        postOnly: true,
                        reduceOnly: true,
                        tags: ["FDC_PASSIVE_TRIM"]);
                    s.ActiveOrderId = order.ClientOrderId;
                    SubmitOrder(order);
                    anyActionRequired = true;
                }
            }
        }

        // Pass 2: Passive PostOnly opens and same-side additions bounded by current free margin.
        decimal freeQuote = account.BalanceFree(_settlementCurrency)?.Amount ?? 0m;
        decimal maxAdditionalNotional = Math.Max(0m, freeQuote * Config.MaxMarginUtilization * Config.Leverage);

        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            if (s.Instrument is null || s.LastClose <= 0m)
            {
                continue;
            }

            decimal signedQty = Portfolio.NetPosition(key);
            decimal currentWeight = (signedQty * s.LastClose) / equity;
            decimal targetWeight = targetWeights.TryGetValue(key, out decimal tw) ? tw : 0m;

            if (targetWeight == 0m)
            {
                continue;
            }

            if ((signedQty > 0m && targetWeight < 0m) || (signedQty < 0m && targetWeight > 0m))
            {
                anyActionRequired = true;
                continue;
            }

            if (s.ActiveOrderId is not null || Math.Abs(targetWeight) <= Math.Abs(currentWeight))
            {
                continue;
            }

            if (!FundingDispersionMath.ShouldRebalance(currentWeight, targetWeight, Config.RebalanceDeadband))
            {
                continue;
            }

            anyActionRequired = true;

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
            Price passivePx = FundingDispersionMath.ComputePassiveLimitPrice(s.Instrument, entrySide, s.LastClose, Config.PassiveOffsetBps);
            string tag = signedQty == 0m
                ? (targetWeight > 0m ? "FDC_PASSIVE_LONG" : "FDC_PASSIVE_SHORT")
                : "FDC_PASSIVE_ADD";

            LimitOrder order = OrderFactory.Limit(
                key,
                entrySide,
                addQty,
                passivePx,
                TimeInForce.Gtc,
                postOnly: true,
                tags: [tag]);
            s.ActiveOrderId = order.ClientOrderId;
            SubmitOrder(order);

            decimal usedNotional = addQty.Value * s.LastClose * (1m + Config.FeeReserveRatio);
            maxAdditionalNotional = Math.Max(0m, maxAdditionalNotional - usedNotional);
        }

        return anyActionRequired;
    }

    private void ExecuteTargetWeightsMarketSweep(
        Account account,
        decimal equity,
        IReadOnlyDictionary<MarketKey, decimal> targetWeights,
        string tagPrefix)
    {
        // Pass 1: Market exits, flip closes, and same-side reductions first to release margin immediately.
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            if (s.Instrument is null || s.LastClose <= 0m)
            {
                continue;
            }

            decimal signedQty = Portfolio.NetPosition(key);
            if (signedQty == 0m)
            {
                continue;
            }

            decimal currentWeight = (signedQty * s.LastClose) / equity;
            decimal targetWeight = targetWeights.TryGetValue(key, out decimal tw) ? tw : 0m;
            if (!FundingDispersionMath.ShouldRebalance(currentWeight, targetWeight, Config.RebalanceDeadband))
            {
                continue;
            }

            bool closingToFlat = targetWeight == 0m;
            bool flippingSide = (signedQty > 0m && targetWeight < 0m) || (signedQty < 0m && targetWeight > 0m);

            if (closingToFlat || flippingSide)
            {
                Quantity closeQty = s.Instrument.MakeQuantity(Math.Abs(signedQty), roundDown: true);
                if (IsValidOrderSize(s.Instrument, closeQty, s.LastClose, isReduceOnlyClose: true))
                {
                    OrderSide closeSide = signedQty > 0m ? OrderSide.Sell : OrderSide.Buy;
                    MarketOrder order = OrderFactory.Market(
                        key,
                        closeSide,
                        closeQty,
                        TimeInForce.Gtc,
                        reduceOnly: true,
                        tags: [flippingSide ? $"{tagPrefix}_FLIP_CLOSE" : $"{tagPrefix}_EXIT"]);
                    s.ActiveOrderId = order.ClientOrderId;
                    SubmitOrder(order);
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
                    MarketOrder order = OrderFactory.Market(
                        key,
                        trimSide,
                        roundedTrim,
                        TimeInForce.Gtc,
                        reduceOnly: true,
                        tags: [$"{tagPrefix}_TRIM"]);
                    s.ActiveOrderId = order.ClientOrderId;
                    SubmitOrder(order);
                }
            }
        }

        // Refresh free margin after synchronous Pass-1 reductions.
        decimal freeQuote = account.BalanceFree(_settlementCurrency)?.Amount ?? 0m;
        decimal maxAdditionalNotional = Math.Max(0m, freeQuote * Config.MaxMarginUtilization * Config.Leverage);

        // Pass 2: Market opens and same-side additions to restore exact dollar-neutral targets.
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState s = _assets[key];
            if (s.Instrument is null || s.LastClose <= 0m)
            {
                continue;
            }

            decimal signedQty = Portfolio.NetPosition(key);
            decimal currentWeight = (signedQty * s.LastClose) / equity;
            decimal targetWeight = targetWeights.TryGetValue(key, out decimal tw) ? tw : 0m;

            if (targetWeight == 0m)
            {
                continue;
            }

            if ((signedQty > 0m && targetWeight < 0m) || (signedQty < 0m && targetWeight > 0m))
            {
                _pendingFollowUpSweep = true;
                continue;
            }

            if (s.ActiveOrderId is { } activeId)
            {
                Order? active = Cache.Order(activeId);
                if (active is { IsClosed: false })
                {
                    _pendingFollowUpSweep = true;
                    continue;
                }

                s.ActiveOrderId = null;
            }

            if (Math.Abs(targetWeight) <= Math.Abs(currentWeight))
            {
                continue;
            }

            if (!FundingDispersionMath.ShouldRebalance(currentWeight, targetWeight, Config.RebalanceDeadband))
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
                ? (targetWeight > 0m ? $"{tagPrefix}_LONG" : $"{tagPrefix}_SHORT")
                : $"{tagPrefix}_ADD";

            MarketOrder order = OrderFactory.Market(
                key,
                entrySide,
                addQty,
                TimeInForce.Gtc,
                tags: [tag]);
            s.ActiveOrderId = order.ClientOrderId;
            SubmitOrder(order);

            decimal usedNotional = addQty.Value * s.LastClose * (1m + Config.FeeReserveRatio);
            maxAdditionalNotional = Math.Max(0m, maxAdditionalNotional - usedNotional);
        }
    }

    private bool IsValidOrderSize(Instrument instrument, Quantity quantity, decimal referencePrice, bool isReduceOnlyClose = false)
    {
        if (quantity.Value <= 0m)
        {
            return false;
        }

        if (instrument.MinQuantity is { } minQty && quantity.Value < minQty.Value)
        {
            return false;
        }

        if (isReduceOnlyClose)
        {
            return true;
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
        if (e.LiquiditySide == LiquiditySide.Maker)
        {
            _makerFillCount++;
        }
        else if (e.LiquiditySide == LiquiditySide.Taker)
        {
            _takerFillCount++;
        }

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
        _rejectedOrderCount++;
        if (_assets.TryGetValue(e.MarketKey, out AssetState? s) && s.ActiveOrderId == e.ClientOrderId)
        {
            s.ActiveOrderId = null;
        }
    }

    protected override void OnOrderDenied(OrderDenied e)
    {
        _rejectedOrderCount++;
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
