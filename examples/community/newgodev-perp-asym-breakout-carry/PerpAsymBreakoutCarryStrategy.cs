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

namespace Newgodev.Strategies.PerpAsymBreakoutCarry;

public sealed record PerpAssetConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }
}

public sealed record PerpAsymBreakoutCarryConfig : StrategyConfig
{
    public required Venue Venue { get; init; }

    public required IReadOnlyList<PerpAssetConfig> Assets { get; init; }

    public string SettlementCurrency { get; init; } = "USDT";

    public int FastEmaPeriod { get; init; } = 72;

    public int SlowEmaPeriod { get; init; } = 240;

    public int AtrPeriod { get; init; } = 20;

    public int BaselineAtrEmaPeriod { get; init; } = 120;

    public int LongEntryLookbackBars { get; init; } = 30;

    public int ShortEntryLookbackBars { get; init; } = 20;

    public decimal EntryAtrBuffer { get; init; } = 0.25m;

    public decimal MaxChaseAtr { get; init; } = 2.00m;

    public decimal MaxVolExpansionRatio { get; init; } = 1.85m;

    public decimal MinCloseConviction { get; init; } = 0.55m;

    public decimal LongStopAtrMult { get; init; } = 2.50m;

    public decimal ShortStopAtrMult { get; init; } = 2.25m;

    public decimal LongRiskPct { get; init; } = 0.0100m;

    public decimal ShortRiskPct { get; init; } = 0.0075m;

    public decimal BreakevenTriggerR { get; init; } = 1.50m;

    public decimal BreakevenFeeBufferPct { get; init; } = 0.0025m;

    public decimal TrailArmR { get; init; } = 1.00m;

    public decimal LongTrailAtrMult { get; init; } = 3.50m;

    public decimal ShortTrailAtrMult { get; init; } = 3.00m;

    public decimal LongClimaxFundingZ { get; init; } = 2.50m;

    public decimal ShortClimaxFundingZ { get; init; } = -2.20m;

    public decimal LongClimaxTrailAtrMult { get; init; } = 2.00m;

    public decimal ShortClimaxTrailAtrMult { get; init; } = 1.75m;

    public bool ExitOnSlowEmaFlip { get; init; } = true;

    public int CooldownBarsAfterLoss { get; init; } = 12;

    public int FundingEmaPeriod { get; init; } = 21;

    public int FundingHistoryWindow { get; init; } = 90;

    public int MinFundingSamples { get; init; } = 12;

    public decimal MaxLongFundingRate { get; init; } = 0.00045m;

    public decimal MaxLongFundingZ { get; init; } = 2.00m;

    public decimal MaxShortAdverseFundingRate { get; init; } = 0.00035m;

    public decimal MinShortFundingZ { get; init; } = -1.75m;

    public decimal MildCrowdingZ { get; init; } = 1.00m;

    public decimal PositiveCarryBonusMult { get; init; } = 1.15m;

    public decimal MildCrowdingScaleMult { get; init; } = 0.75m;

    public decimal EmergencyAdverseFundingRate { get; init; } = 0.00080m;

    public decimal MaxSingleAssetWeight { get; init; } = 0.40m;

    public decimal MaxPortfolioGrossExposure { get; init; } = 1.40m;

    public decimal MaxMarginUtilization { get; init; } = 0.85m;

    public decimal Leverage { get; init; } = 2.0m;

    public decimal SoftDrawdownLimit { get; init; } = 0.10m;

    public decimal HardDrawdownLimit { get; init; } = 0.20m;

    public decimal RecoveryDrawdownLimit { get; init; } = 0.05m;

    public decimal DefensiveFloorScale { get; init; } = 0.45m;

    public decimal MinOrderNotionalQuote { get; init; } = 25m;

    public decimal FeeReserveRatio { get; init; } = 0.0010m;
}

/// <summary>
/// 4-Major Asymmetric Long/Short Perpetual Volatility-Buffered Breakout Strategy with
/// Funding-Crowding Veto, Positive-Carry Risk Tilt, and Funding-Climax Dynamic Trail Tightening.
/// Features:
///   - 100% pure-decimal arithmetic (zero IEEE-754 binary floating-point operations)
///   - Asymmetric Long vs Short Donchian lookbacks, stop distances, risk budgets, and trailing multipliers
///   - Completed-bar ATR breakout buffer + anti-chase cap + bar close-conviction filter + vol blow-off cap
///   - Native SubscribeFundingRates / OnFundingRate crowding Z-score gate &amp; climax profit-protection trail
///   - Intra-timestamp arrival-order invariant two-pass margin-safe LimitOrder execution + full OnSave/OnLoad.
/// </summary>
public sealed class PerpAsymBreakoutCarryStrategy : Strategy<PerpAsymBreakoutCarryConfig>
{
    private const string StateKey = "perp_asym_breakout_carry_state_v1";

    private sealed class AssetState
    {
        public required MarketKey MarketKey { get; init; }

        public required CandleSeries CandleSeries { get; init; }

        public Instrument? Instrument { get; set; }

        public List<decimal> PriorHighs { get; } = new();

        public List<decimal> PriorLows { get; } = new();

        public List<decimal> FundingHistory { get; } = new();

        public decimal? FastEma { get; set; }

        public decimal? SlowEma { get; set; }

        public decimal? Atr { get; set; }

        public decimal? BaselineAtr { get; set; }

        public decimal? PreviousClose { get; set; }

        public decimal? FundingEma { get; set; }

        public int FundingUpdateCount { get; set; }

        public int BarsObserved { get; set; }

        public decimal LastOpen { get; set; }

        public decimal LastHigh { get; set; }

        public decimal LastLow { get; set; }

        public decimal LastClose { get; set; }

        public int ActiveSide { get; set; }

        public decimal EntryPrice { get; set; }

        public decimal InitialRiskPerUnit { get; set; }

        public decimal StopPrice { get; set; }

        public decimal PeakOrTrough { get; set; }

        public bool BreakevenLocked { get; set; }

        public int LongCooldownRemaining { get; set; }

        public int ShortCooldownRemaining { get; set; }

        public ClientOrderId? ActiveOrderId { get; set; }
    }

    private sealed class PersistedState
    {
        public decimal HighWaterMark { get; set; }

        public bool DrawdownBrakeLatched { get; set; }

        public int BarStepsElapsed { get; set; }

        public Dictionary<string, PersistedAssetState> Assets { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class PersistedAssetState
    {
        public List<decimal> PriorHighs { get; set; } = new();

        public List<decimal> PriorLows { get; set; } = new();

        public List<decimal> FundingHistory { get; set; } = new();

        public decimal? FastEma { get; set; }

        public decimal? SlowEma { get; set; }

        public decimal? Atr { get; set; }

        public decimal? BaselineAtr { get; set; }

        public decimal? PreviousClose { get; set; }

        public decimal? FundingEma { get; set; }

        public int FundingUpdateCount { get; set; }

        public int BarsObserved { get; set; }

        public decimal LastClose { get; set; }

        public int ActiveSide { get; set; }

        public decimal EntryPrice { get; set; }

        public decimal InitialRiskPerUnit { get; set; }

        public decimal StopPrice { get; set; }

        public decimal PeakOrTrough { get; set; }

        public bool BreakevenLocked { get; set; }

        public int LongCooldownRemaining { get; set; }

        public int ShortCooldownRemaining { get; set; }

        public string? ActiveOrderId { get; set; }
    }

    private readonly Dictionary<MarketKey, AssetState> _assets = new();
    private readonly List<MarketKey> _orderedKeys = new();
    private readonly HashSet<MarketKey> _seenAtCurrentTimestamp = new();
    private readonly Currency _settlementCurrency;
    private readonly int _maxChannelLength;
    private UnixNanos _pendingTimestamp;
    private decimal _highWaterMark;
    private bool _drawdownBrakeLatched;
    private int _barStepsElapsed;

    public PerpAsymBreakoutCarryStrategy(PerpAsymBreakoutCarryConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Assets is null || config.Assets.Count == 0)
        {
            throw new ArgumentException("At least one perpetual asset must be configured.", nameof(config));
        }

        if (config.FastEmaPeriod < 2 || config.SlowEmaPeriod <= config.FastEmaPeriod)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "EMA periods must satisfy 2 <= FastEmaPeriod < SlowEmaPeriod.");
        }

        if (config.AtrPeriod < 2 || config.BaselineAtrEmaPeriod < config.AtrPeriod)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "ATR periods must satisfy 2 <= AtrPeriod <= BaselineAtrEmaPeriod.");
        }

        if (config.LongEntryLookbackBars < 2 || config.ShortEntryLookbackBars < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Entry lookbacks must be >= 2 bars.");
        }

        if (config.EntryAtrBuffer < 0m || config.MaxChaseAtr < 0m || config.MinCloseConviction < 0.5m || config.MinCloseConviction > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "ATR buffer/chase must be non-negative and MinCloseConviction in [0.5, 1].");
        }

        if (config.LongStopAtrMult <= 0m || config.ShortStopAtrMult <= 0m || config.LongRiskPct <= 0m || config.ShortRiskPct <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Stop ATR multipliers and risk percentages must be strictly positive.");
        }

        if (config.LongTrailAtrMult <= 0m || config.ShortTrailAtrMult <= 0m || config.LongClimaxTrailAtrMult <= 0m || config.ShortClimaxTrailAtrMult <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Trailing ATR multipliers must be strictly positive.");
        }

        if (config.FundingEmaPeriod < 1 || config.FundingHistoryWindow < 2 || config.MinFundingSamples < 0 || config.CooldownBarsAfterLoss < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Funding and cooldown parameters are out of range.");
        }

        if (config.MaxSingleAssetWeight <= 0m || config.MaxPortfolioGrossExposure <= 0m || config.Leverage <= 0m || config.MaxMarginUtilization <= 0m || config.MaxMarginUtilization > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Exposure, leverage, and margin utilization bounds must be valid and positive.");
        }

        if (config.SoftDrawdownLimit < 0m || config.HardDrawdownLimit <= config.SoftDrawdownLimit || config.RecoveryDrawdownLimit > config.SoftDrawdownLimit || config.DefensiveFloorScale <= 0m || config.DefensiveFloorScale > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Drawdown limits must satisfy 0 <= Recovery <= Soft < Hard and DefensiveFloorScale in (0, 1].");
        }

        _settlementCurrency = Currency.FromCode(config.SettlementCurrency);
        _maxChannelLength = Math.Max(config.LongEntryLookbackBars, config.ShortEntryLookbackBars);

        foreach (PerpAssetConfig assetCfg in config.Assets.OrderBy(a => a.MarketKey.Value, StringComparer.Ordinal))
        {
            if (_assets.ContainsKey(assetCfg.MarketKey))
            {
                throw new ArgumentException($"Duplicate asset '{assetCfg.MarketKey}' configured.", nameof(config));
            }

            AssetState state = new()
            {
                MarketKey = assetCfg.MarketKey,
                CandleSeries = assetCfg.CandleSeries,
            };
            _assets.Add(state.MarketKey, state);
            _orderedKeys.Add(state.MarketKey);
        }
    }

    internal decimal HighWaterMark => _highWaterMark;

    internal bool DrawdownBrakeLatched => _drawdownBrakeLatched;

    internal int BarStepsElapsed => _barStepsElapsed;

    internal int TotalFundingUpdatesObserved => _assets.Values.Sum(a => a.FundingUpdateCount);

    internal decimal? FundingEmaOf(MarketKey key) => _assets.TryGetValue(key, out AssetState? a) ? a.FundingEma : null;

    internal int ActiveSideOf(MarketKey key) => _assets.TryGetValue(key, out AssetState? a) ? a.ActiveSide : 0;

    internal decimal StopPriceOf(MarketKey key) => _assets.TryGetValue(key, out AssetState? a) ? a.StopPrice : 0m;

    internal int BarsObservedOf(MarketKey key) => _assets.TryGetValue(key, out AssetState? a) ? a.BarsObserved : 0;

    protected override void OnStart()
    {
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState asset = _assets[key];
            asset.Instrument = Cache.Instrument(key);
            if (asset.Instrument is null)
            {
                Log.LogError("Perpetual instrument {MarketKey} not found in cache; skipping subscription.", key);
                continue;
            }

            SubscribeBars(asset.CandleSeries);
            SubscribeFundingRates(key);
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

        foreach (AssetState a in _assets.Values)
        {
            a.PriorHighs.Clear();
            a.PriorLows.Clear();
            a.FundingHistory.Clear();
            a.FastEma = null;
            a.SlowEma = null;
            a.Atr = null;
            a.BaselineAtr = null;
            a.PreviousClose = null;
            a.FundingEma = null;
            a.FundingUpdateCount = 0;
            a.BarsObserved = 0;
            a.LastOpen = 0m;
            a.LastHigh = 0m;
            a.LastLow = 0m;
            a.LastClose = 0m;
            a.ActiveSide = 0;
            a.EntryPrice = 0m;
            a.InitialRiskPerUnit = 0m;
            a.StopPrice = 0m;
            a.PeakOrTrough = 0m;
            a.BreakevenLocked = false;
            a.LongCooldownRemaining = 0;
            a.ShortCooldownRemaining = 0;
            a.ActiveOrderId = null;
        }
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        PersistedState payload = new()
        {
            HighWaterMark = _highWaterMark,
            DrawdownBrakeLatched = _drawdownBrakeLatched,
            BarStepsElapsed = _barStepsElapsed,
        };

        foreach (MarketKey key in _orderedKeys)
        {
            AssetState a = _assets[key];
            payload.Assets[key.Value] = new PersistedAssetState
            {
                PriorHighs = new List<decimal>(a.PriorHighs),
                PriorLows = new List<decimal>(a.PriorLows),
                FundingHistory = new List<decimal>(a.FundingHistory),
                FastEma = a.FastEma,
                SlowEma = a.SlowEma,
                Atr = a.Atr,
                BaselineAtr = a.BaselineAtr,
                PreviousClose = a.PreviousClose,
                FundingEma = a.FundingEma,
                FundingUpdateCount = a.FundingUpdateCount,
                BarsObserved = a.BarsObserved,
                LastClose = a.LastClose,
                ActiveSide = a.ActiveSide,
                EntryPrice = a.EntryPrice,
                InitialRiskPerUnit = a.InitialRiskPerUnit,
                StopPrice = a.StopPrice,
                PeakOrTrough = a.PeakOrTrough,
                BreakevenLocked = a.BreakevenLocked,
                LongCooldownRemaining = a.LongCooldownRemaining,
                ShortCooldownRemaining = a.ShortCooldownRemaining,
                ActiveOrderId = a.ActiveOrderId?.Value,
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

        foreach (MarketKey key in _orderedKeys)
        {
            if (!restored.Assets.TryGetValue(key.Value, out PersistedAssetState? saved))
            {
                continue;
            }

            AssetState a = _assets[key];
            a.PriorHighs.Clear();
            a.PriorHighs.AddRange(saved.PriorHighs);
            a.PriorLows.Clear();
            a.PriorLows.AddRange(saved.PriorLows);
            a.FundingHistory.Clear();
            a.FundingHistory.AddRange(saved.FundingHistory);
            a.FastEma = saved.FastEma;
            a.SlowEma = saved.SlowEma;
            a.Atr = saved.Atr;
            a.BaselineAtr = saved.BaselineAtr;
            a.PreviousClose = saved.PreviousClose;
            a.FundingEma = saved.FundingEma;
            a.FundingUpdateCount = saved.FundingUpdateCount;
            a.BarsObserved = saved.BarsObserved;
            a.LastClose = saved.LastClose;
            a.ActiveSide = saved.ActiveSide;
            a.EntryPrice = saved.EntryPrice;
            a.InitialRiskPerUnit = saved.InitialRiskPerUnit;
            a.StopPrice = saved.StopPrice;
            a.PeakOrTrough = saved.PeakOrTrough;
            a.BreakevenLocked = saved.BreakevenLocked;
            a.LongCooldownRemaining = saved.LongCooldownRemaining;
            a.ShortCooldownRemaining = saved.ShortCooldownRemaining;
            a.ActiveOrderId = string.IsNullOrWhiteSpace(saved.ActiveOrderId)
                ? null
                : new ClientOrderId(saved.ActiveOrderId);
        }
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (!_assets.TryGetValue(update.MarketKey, out AssetState? asset))
        {
            return;
        }

        asset.FundingEma = AsymBreakoutMath.UpdateEma(asset.FundingEma, update.Rate, Config.FundingEmaPeriod);
        asset.FundingHistory.Add(update.Rate);
        if (asset.FundingHistory.Count > Config.FundingHistoryWindow)
        {
            asset.FundingHistory.RemoveAt(0);
        }

        asset.FundingUpdateCount++;
    }

    protected override void OnBar(Bar bar)
    {
        MarketKey key = bar.CandleSeries.MarketKey;
        if (!_assets.TryGetValue(key, out AssetState? asset) || asset.Instrument is null)
        {
            return;
        }

        if (_seenAtCurrentTimestamp.Count > 0 && bar.EventTime != _pendingTimestamp)
        {
            EvaluatePortfolioStep();
            _seenAtCurrentTimestamp.Clear();
        }

        _pendingTimestamp = bar.EventTime;
        asset.LastOpen = bar.Open.Value;
        asset.LastHigh = bar.High.Value;
        asset.LastLow = bar.Low.Value;
        asset.LastClose = bar.Close.Value;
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
            AssetState a = _assets[key];
            if (a.Instrument is null || a.LastClose <= 0m)
            {
                continue;
            }

            foreach (Position pos in Cache.PositionsOpen(marketKey: key, strategyId: StrategyId))
            {
                if (pos.SignedQuantity != 0m)
                {
                    unrealized += (a.LastClose - pos.AvgPxOpen) * pos.SignedQuantity * a.Instrument.Multiplier.Value;
                }
            }
        }

        return walletBalance + unrealized;
    }

    private void CancelActiveOrder(AssetState asset)
    {
        if (asset.ActiveOrderId is not { } orderId)
        {
            return;
        }

        Order? order = Cache.Order(orderId);
        if (order is { IsClosed: false } && order.Status != OrderStatus.PendingCancel)
        {
            CancelOrder(order);
        }

        asset.ActiveOrderId = null;
    }

    private static void ResetPositionState(AssetState asset)
    {
        asset.ActiveSide = 0;
        asset.EntryPrice = 0m;
        asset.InitialRiskPerUnit = 0m;
        asset.StopPrice = 0m;
        asset.PeakOrTrough = 0m;
        asset.BreakevenLocked = false;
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

        DrawdownBrakeResult ddResult = AsymBreakoutMath.EvaluateDrawdownBrake(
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

        foreach (MarketKey key in _orderedKeys)
        {
            CancelActiveOrder(_assets[key]);
        }

        List<(AssetState Asset, int Side, decimal TargetWeight)> freshEntries = new();
        List<(AssetState Asset, decimal SignedPos, string Tag)> exits = new();
        decimal existingGrossWeight = 0m;

        // Deterministic sorted iteration ensures bit-for-bit invariance to bar arrival order.
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState asset = _assets[key];
            if (!_seenAtCurrentTimestamp.Contains(key) || asset.Instrument is null || asset.LastClose <= 0m)
            {
                decimal staleQty = Portfolio.NetPosition(key);
                if (staleQty != 0m && asset.LastClose > 0m)
                {
                    existingGrossWeight += Math.Abs((staleQty * asset.LastClose) / equity);
                }

                continue;
            }

            if (asset.LongCooldownRemaining > 0)
            {
                asset.LongCooldownRemaining--;
            }

            if (asset.ShortCooldownRemaining > 0)
            {
                asset.ShortCooldownRemaining--;
            }

            // Update indicators using current bar (priorHighs/priorLows strictly exclude current bar).
            decimal tr = AsymBreakoutMath.ComputeTrueRange(asset.LastHigh, asset.LastLow, asset.PreviousClose);
            asset.Atr = AsymBreakoutMath.UpdateWilderAtr(asset.Atr, tr, Config.AtrPeriod);
            asset.BaselineAtr = AsymBreakoutMath.UpdateEma(asset.BaselineAtr, asset.Atr.Value, Config.BaselineAtrEmaPeriod);
            asset.FastEma = AsymBreakoutMath.UpdateEma(asset.FastEma, asset.LastClose, Config.FastEmaPeriod);
            asset.SlowEma = AsymBreakoutMath.UpdateEma(asset.SlowEma, asset.LastClose, Config.SlowEmaPeriod);
            asset.BarsObserved++;

            FundingCrowdingStats funding = AsymBreakoutMath.ComputeFundingCrowding(
                asset.FundingHistory,
                asset.FundingEma,
                Config.MinFundingSamples);

            decimal netPos = Portfolio.NetPosition(key);
            if (asset.ActiveSide != 0 && netPos == 0m)
            {
                ResetPositionState(asset);
            }

            if (asset.ActiveSide != 0 && netPos != 0m)
            {
                ExitEvaluation exitEval = AsymBreakoutMath.EvaluateOpenPositionExit(
                    asset.ActiveSide,
                    asset.LastClose,
                    asset.EntryPrice,
                    asset.InitialRiskPerUnit,
                    asset.StopPrice,
                    asset.PeakOrTrough,
                    asset.BreakevenLocked,
                    asset.Atr ?? 0m,
                    asset.SlowEma ?? 0m,
                    funding,
                    Config.BreakevenTriggerR,
                    Config.BreakevenFeeBufferPct,
                    Config.TrailArmR,
                    Config.LongTrailAtrMult,
                    Config.ShortTrailAtrMult,
                    Config.LongClimaxFundingZ,
                    Config.ShortClimaxFundingZ,
                    Config.LongClimaxTrailAtrMult,
                    Config.ShortClimaxTrailAtrMult,
                    Config.EmergencyAdverseFundingRate,
                    Config.ExitOnSlowEmaFlip);

                if (exitEval.Reason != PositionExitReason.None)
                {
                    bool wasLoss = ((asset.LastClose - asset.EntryPrice) * asset.ActiveSide) < 0m;
                    if (wasLoss)
                    {
                        if (asset.ActiveSide > 0)
                        {
                            asset.LongCooldownRemaining = Config.CooldownBarsAfterLoss;
                        }
                        else
                        {
                            asset.ShortCooldownRemaining = Config.CooldownBarsAfterLoss;
                        }
                    }

                    ResetPositionState(asset);
                    string tag = exitEval.Reason switch
                    {
                        PositionExitReason.StopLoss => "BREAKOUT_STOP",
                        PositionExitReason.TrailingStop => "BREAKOUT_TRAIL",
                        PositionExitReason.EmergencyFunding => "BREAKOUT_FUND_EXIT",
                        PositionExitReason.TrendFlip => "BREAKOUT_TREND_EXIT",
                        _ => "BREAKOUT_EXIT",
                    };
                    exits.Add((asset, netPos, tag));
                }
                else
                {
                    asset.StopPrice = exitEval.UpdatedStopPrice;
                    asset.PeakOrTrough = exitEval.UpdatedPeakOrTrough;
                    asset.BreakevenLocked = exitEval.BreakevenLocked;
                    existingGrossWeight += Math.Abs((netPos * asset.LastClose) / equity);
                }
            }
            else if (asset.BarsObserved >= Config.SlowEmaPeriod && netPos == 0m)
            {
                EntryEvaluation entry = AsymBreakoutMath.EvaluateBreakoutEntry(
                    asset.LastHigh,
                    asset.LastLow,
                    asset.LastClose,
                    asset.FastEma ?? 0m,
                    asset.SlowEma ?? 0m,
                    asset.Atr ?? 0m,
                    asset.BaselineAtr ?? 0m,
                    asset.PriorHighs,
                    asset.PriorLows,
                    funding,
                    Config.LongEntryLookbackBars,
                    Config.ShortEntryLookbackBars,
                    Config.EntryAtrBuffer,
                    Config.MaxChaseAtr,
                    Config.MaxVolExpansionRatio,
                    Config.MinCloseConviction,
                    Config.LongStopAtrMult,
                    Config.ShortStopAtrMult,
                    Config.LongRiskPct,
                    Config.ShortRiskPct,
                    Config.MaxLongFundingRate,
                    Config.MaxLongFundingZ,
                    Config.MaxShortAdverseFundingRate,
                    Config.MinShortFundingZ,
                    Config.MildCrowdingZ,
                    Config.PositiveCarryBonusMult,
                    Config.MildCrowdingScaleMult,
                    asset.LongCooldownRemaining > 0,
                    asset.ShortCooldownRemaining > 0);

                if (entry.Signal != BreakoutSignal.None)
                {
                    int side = (int)entry.Signal;
                    decimal targetWeight = AsymBreakoutMath.ComputeTargetPositionWeight(
                        asset.LastClose,
                        entry.InitialRiskPerUnit,
                        entry.BaseRiskPct,
                        entry.FundingRiskMultiplier,
                        ddResult.ExposureScale,
                        Config.MaxSingleAssetWeight);

                    if (targetWeight > 0m)
                    {
                        asset.ActiveSide = side;
                        asset.EntryPrice = asset.LastClose;
                        asset.InitialRiskPerUnit = entry.InitialRiskPerUnit;
                        asset.StopPrice = entry.InitialStopPrice;
                        asset.PeakOrTrough = asset.LastClose;
                        asset.BreakevenLocked = false;
                        freshEntries.Add((asset, side, targetWeight));
                    }
                }
            }

            // Append completed bar to rolling channel AFTER signal evaluation (strictly zero lookahead).
            asset.PriorHighs.Add(asset.LastHigh);
            asset.PriorLows.Add(asset.LastLow);
            if (asset.PriorHighs.Count > _maxChannelLength)
            {
                asset.PriorHighs.RemoveAt(0);
                asset.PriorLows.RemoveAt(0);
            }

            asset.PreviousClose = asset.LastClose;
        }

        // Pass 1: Flatten exiting positions synchronously first to release margin.
        foreach ((AssetState asset, decimal signedPos, string tag) in exits)
        {
            SubmitReduceClose(asset, signedPos, tag);
        }

        if (freshEntries.Count == 0)
        {
            return;
        }

        // Pass 2: Enforce portfolio gross cap AND live free-margin budget uniformly across fresh entries.
        decimal maxGross = Config.MaxPortfolioGrossExposure * ddResult.ExposureScale;
        decimal remainingGrossWeight = Math.Max(0m, maxGross - existingGrossWeight);
        decimal requestedGrossWeight = freshEntries.Sum(e => e.TargetWeight);

        if (remainingGrossWeight <= 0m || requestedGrossWeight <= 0m)
        {
            foreach ((AssetState asset, _, _) in freshEntries)
            {
                ResetPositionState(asset);
            }

            return;
        }

        decimal capScale = requestedGrossWeight > remainingGrossWeight
            ? remainingGrossWeight / requestedGrossWeight
            : 1m;

        decimal freeQuote = account.BalanceFree(_settlementCurrency)?.Amount ?? 0m;
        decimal maxAdditionalNotional = Math.Max(0m, freeQuote * Config.MaxMarginUtilization * Config.Leverage);
        decimal totalNotionalWithFee = freshEntries.Sum(e => e.TargetWeight * capScale * equity * (1m + Config.FeeReserveRatio));
        decimal marginScale = totalNotionalWithFee > maxAdditionalNotional && totalNotionalWithFee > 0m
            ? maxAdditionalNotional / totalNotionalWithFee
            : 1m;

        decimal finalScale = capScale * marginScale;
        foreach ((AssetState asset, int side, decimal rawWeight) in freshEntries)
        {
            decimal targetNotional = rawWeight * finalScale * equity;
            Quantity qty = asset.Instrument!.MakeQuantity(targetNotional / asset.LastClose, roundDown: true);
            if (!IsValidOrderSize(asset.Instrument, qty, asset.LastClose))
            {
                ResetPositionState(asset);
                continue;
            }

            OrderSide orderSide = side > 0 ? OrderSide.Buy : OrderSide.Sell;
            string tag = side > 0 ? "BREAKOUT_LONG" : "BREAKOUT_SHORT";
            LimitOrder order = OrderFactory.Limit(
                asset.MarketKey,
                orderSide,
                qty,
                asset.Instrument.MakePrice(asset.LastClose),
                TimeInForce.Gtc,
                reduceOnly: false,
                tags: [tag]);

            asset.ActiveOrderId = order.ClientOrderId;
            SubmitOrder(order);
        }
    }

    private void SubmitReduceClose(AssetState asset, decimal signedPos, string tag)
    {
        if (asset.Instrument is null || signedPos == 0m)
        {
            return;
        }

        Quantity closeQty = asset.Instrument.MakeQuantity(Math.Abs(signedPos), roundDown: true);
        if (!IsValidOrderSize(asset.Instrument, closeQty, asset.LastClose))
        {
            return;
        }

        OrderSide side = signedPos > 0m ? OrderSide.Sell : OrderSide.Buy;
        LimitOrder order = OrderFactory.Limit(
            asset.MarketKey,
            side,
            closeQty,
            asset.Instrument.MakePrice(asset.LastClose),
            TimeInForce.Gtc,
            reduceOnly: true,
            tags: [tag]);

        asset.ActiveOrderId = order.ClientOrderId;
        SubmitOrder(order);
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
        if (_assets.TryGetValue(e.MarketKey, out AssetState? asset) && asset.ActiveOrderId == e.ClientOrderId)
        {
            Order? ord = Cache.Order(e.ClientOrderId);
            if (ord is null || ord.IsClosed)
            {
                asset.ActiveOrderId = null;
            }
        }
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        if (_assets.TryGetValue(e.MarketKey, out AssetState? asset) && asset.ActiveOrderId == e.ClientOrderId)
        {
            asset.ActiveOrderId = null;
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        if (_assets.TryGetValue(e.MarketKey, out AssetState? asset) && asset.ActiveOrderId == e.ClientOrderId)
        {
            asset.ActiveOrderId = null;
            if (Portfolio.NetPosition(e.MarketKey) == 0m)
            {
                ResetPositionState(asset);
            }
        }
    }

    protected override void OnStop()
    {
        CancelAllOrdersAllInstruments();
        foreach (AssetState a in _assets.Values)
        {
            a.ActiveOrderId = null;
        }
    }
}
