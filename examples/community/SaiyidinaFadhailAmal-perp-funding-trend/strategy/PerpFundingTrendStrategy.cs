using System.Globalization;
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

namespace PerpFundingTrend.Strategy;

/// <summary>
/// Configuration for <see cref="PerpFundingTrendStrategy"/>: a multi-contract long-short
/// perpetual trend-following and realized funding-carry alignment strategy built for BYTEX
/// margin accounts with deterministic fixed-point arithmetic and restart-safe state persistence.
/// </summary>
public sealed record PerpFundingTrendConfig : StrategyConfig
{
    /// <summary>Synchronized perpetual swap candle series (one per liquid USD-M contract).</summary>
    public required IReadOnlyList<CandleSeries> CandleSeries { get; init; }

    /// <summary>Fast trend EMA period in bars (default 42 4h bars = 7 days).</summary>
    public int FastTrendPeriod { get; init; } = 42;

    /// <summary>Slow trend EMA and momentum lookback in bars (default 168 4h bars = 28 days).</summary>
    public int SlowTrendPeriod { get; init; } = 168;

    /// <summary>Rolling realized-volatility lookback in bars (default 60 4h bars = 10 days).</summary>
    public int VolatilityPeriod { get; init; } = 60;

    /// <summary>Rolling window of realized 8h funding settlements per contract (default 9 = 72h).</summary>
    public int FundingWindow { get; init; } = 9;

    /// <summary>Bars per calendar day used to express volatility in daily units (6 for 4h bars).</summary>
    public int BarsPerDay { get; init; } = 6;

    /// <summary>Target daily portfolio volatility (0.025 = 2.5%/day).</summary>
    public decimal TargetDailyVol { get; init; } = 0.025m;

    /// <summary>Hard ceiling on total gross notional leverage across all long and short legs (1.20 = 1.2x equity).</summary>
    public decimal MaxGrossLeverage { get; init; } = 1.20m;

    /// <summary>Hard ceiling on absolute weight of any single contract (0.45 = 45% of equity).</summary>
    public decimal MaxSingleAssetWeight { get; init; } = 0.45m;

    /// <summary>Adverse rolling 8h funding threshold above which new/existing positions in that direction are vetoed (0.0005 = 5 bps/8h = ~54.8% APR).</summary>
    public decimal MaxAdverseFunding8h { get; init; } = 0.0005m;

    /// <summary>Moderate adverse 8h funding threshold above which position size is scaled down by <see cref="FundingDragScale"/> (0.0002 = 2 bps/8h = ~21.9% APR).</summary>
    public decimal FundingDragThreshold8h { get; init; } = 0.0002m;

    /// <summary>Position weight multiplier applied when a trend position pays moderate adverse funding.</summary>
    public decimal FundingDragScale { get; init; } = 0.65m;

    /// <summary>Allow short perpetual positions during confirmed downtrends (set false only for long-only ablation).</summary>
    public bool AllowShorts { get; init; } = true;

    /// <summary>Enable realized funding-rate crowding veto and carry-drag scaling (set false only for price-only ablation).</summary>
    public bool EnableFundingFilter { get; init; } = true;

    /// <summary>Minimum synchronized bars between scheduled rebalances (12 4h bars = 48h).</summary>
    public int RebalanceBars { get; init; } = 12;

    /// <summary>Weight-drift deadband suppressing fee-burning micro-adjustments (0.06 = 6% of equity; exits and flips bypass).</summary>
    public decimal DeadbandWeight { get; init; } = 0.06m;

    /// <summary>Mark-to-market drawdown (%) that engages the exposure throttle.</summary>
    public decimal DrawdownThrottlePct { get; init; } = 10.0m;

    /// <summary>Drawdown (%) recovery level that releases the exposure throttle.</summary>
    public decimal DrawdownReleasePct { get; init; } = 5.0m;

    /// <summary>Gross exposure multiplier while the drawdown throttle is engaged.</summary>
    public decimal ThrottleScale { get; init; } = 0.50m;

    /// <summary>Minimum order notional in settlement currency to avoid dust fills.</summary>
    public decimal MinOrderNotional { get; init; } = 25m;

    /// <summary>Floor on daily volatility preventing numerical blow-up in quiet markets.</summary>
    public decimal MinDailyVolFloor { get; init; } = 0.005m;

    /// <summary>Optional flag to close all open positions when <c>OnStop()</c> executes.</summary>
    public bool ClosePositionsOnStop { get; init; }
}

/// <summary>
/// Multi-contract long-short perpetual trend-following strategy incorporating live and historical
/// <see cref="FundingRateUpdate"/> streams for crowding protection and carry-aligned risk budgeting.
/// </summary>
public sealed class PerpFundingTrendStrategy : Strategy<PerpFundingTrendConfig>
{
    private const string StateKey = "perp_funding_trend_state";
    private const decimal MarginSafetyBuffer = 0.92m;

    private readonly Dictionary<MarketKey, ContractState> _contracts = new();
    private readonly List<MarketKey> _orderedKeys = [];
    private readonly HashSet<ClientOrderId> _pendingRiskReductions = new();
    private readonly Dictionary<MarketKey, decimal> _pendingOpenSignedNotionals = new();
    private readonly decimal _sqrtBarsPerDay;

    private long _lastSyncedTs = long.MinValue;
    private int _syncedBarCount;
    private int _barsSinceRebalance;
    private decimal _peakEquity;
    private bool _throttled;
    private int _rebalanceEvents;
    private int _fundingUpdatesObserved;
    private int _fundingVetoes;
    private int _fundingDragScalings;
    private int _throttleEngagements;
    private int _deadbandSuppressedLegs;
    private int _longLegsTargeted;
    private int _shortLegsTargeted;

    public PerpFundingTrendStrategy(PerpFundingTrendConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.CandleSeries.Count == 0)
        {
            throw new ArgumentException("At least one perpetual candle series is required.", nameof(config));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(config.FastTrendPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.SlowTrendPeriod, config.FastTrendPeriod);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.VolatilityPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.FundingWindow, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.BarsPerDay, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.RebalanceBars, 1);
        if (config.TargetDailyVol <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "TargetDailyVol must be positive.");
        }

        if (config.MaxGrossLeverage <= 0m || config.MaxGrossLeverage > 5m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "MaxGrossLeverage must be within (0, 5].");
        }

        if (config.MaxSingleAssetWeight <= 0m || config.MaxSingleAssetWeight > config.MaxGrossLeverage)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "MaxSingleAssetWeight must be within (0, MaxGrossLeverage].");
        }

        if (config.MaxAdverseFunding8h <= 0m || config.FundingDragThreshold8h < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Funding thresholds must be non-negative (and MaxAdverseFunding8h > 0).");
        }

        if (config.FundingDragScale <= 0m || config.FundingDragScale > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "FundingDragScale must be within (0, 1].");
        }

        if (config.DeadbandWeight < 0m || config.DeadbandWeight > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "DeadbandWeight must be within [0, 1].");
        }

        if (config.ThrottleScale <= 0m || config.ThrottleScale > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "ThrottleScale must be within (0, 1].");
        }

        _sqrtBarsPerDay = DecimalMath.Sqrt(config.BarsPerDay);
    }

    public int SyncedBarCount => _syncedBarCount;

    public int RebalanceEvents => _rebalanceEvents;

    public int FundingUpdatesObserved => _fundingUpdatesObserved;

    public int FundingVetoes => _fundingVetoes;

    public int FundingDragScalings => _fundingDragScalings;

    public int ThrottleEngagements => _throttleEngagements;

    public int DeadbandSuppressedLegs => _deadbandSuppressedLegs;

    public int LongLegsTargeted => _longLegsTargeted;

    public int ShortLegsTargeted => _shortLegsTargeted;

    public bool IsThrottled => _throttled;

    public decimal PeakEquity => _peakEquity;

    protected override void OnStart()
    {
        _contracts.Clear();
        _orderedKeys.Clear();
        _pendingRiskReductions.Clear();
        _pendingOpenSignedNotionals.Clear();

        foreach (CandleSeries series in Config.CandleSeries)
        {
            Instrument? instrument = Cache.Instrument(series.MarketKey);
            if (instrument is null)
            {
                Log.LogError("Instrument {MarketKey} not found in cache; skipping.", series.MarketKey);
                continue;
            }

            if (_contracts.ContainsKey(series.MarketKey))
            {
                continue;
            }

            ContractState state = new(
                series.MarketKey,
                series,
                instrument,
                Config.FastTrendPeriod,
                Config.SlowTrendPeriod,
                Config.VolatilityPeriod,
                Config.FundingWindow);

            _contracts[series.MarketKey] = state;
            _orderedKeys.Add(series.MarketKey);

            RegisterIndicatorForBars(series, state.FastEma);
            RegisterIndicatorForBars(series, state.SlowEma);
            SubscribeBars(series);
            SubscribeFundingRates(series.MarketKey);
        }

        _orderedKeys.Sort((a, b) => string.Compare(a.Value, b.Value, StringComparison.Ordinal));
        Log.LogInformation(
            "PerpFundingTrendStrategy started with {Count} perpetual contracts (fast={Fast}, slow={Slow}, vol={Vol}, maxGross={Gross}x, fundingFilter={Funding}, shorts={Shorts})",
            _orderedKeys.Count,
            Config.FastTrendPeriod,
            Config.SlowTrendPeriod,
            Config.VolatilityPeriod,
            Config.MaxGrossLeverage.ToString("0.##", CultureInfo.InvariantCulture),
            Config.EnableFundingFilter,
            Config.AllowShorts);
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (!_contracts.TryGetValue(update.MarketKey, out ContractState? contract))
        {
            return;
        }

        contract.ObserveFunding(update.EventTime.Value, update.Rate);
        _fundingUpdatesObserved++;
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision || !_contracts.TryGetValue(bar.CandleSeries.MarketKey, out ContractState? contract))
        {
            return;
        }

        long ts = bar.EventTime.Value;
        contract.ObserveClosedBar(ts, bar.Close.Value);

        if (ts <= _lastSyncedTs || !AllContractsSyncedAt(ts))
        {
            return;
        }

        _lastSyncedTs = ts;
        _syncedBarCount++;
        EvaluateSynchronizedBar();
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (_pendingRiskReductions.Remove(e.ClientOrderId) && _pendingRiskReductions.Count == 0 && _pendingOpenSignedNotionals.Count > 0)
        {
            FlushPendingOpens();
        }
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        if (_pendingRiskReductions.Remove(e.ClientOrderId) && _pendingRiskReductions.Count == 0 && _pendingOpenSignedNotionals.Count > 0)
        {
            FlushPendingOpens();
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        if (_pendingRiskReductions.Remove(e.ClientOrderId) && _pendingRiskReductions.Count == 0 && _pendingOpenSignedNotionals.Count > 0)
        {
            FlushPendingOpens();
        }
    }

    protected override void OnStop()
    {
        _pendingRiskReductions.Clear();
        _pendingOpenSignedNotionals.Clear();
        if (!Config.ClosePositionsOnStop)
        {
            return;
        }

        foreach (MarketKey key in _orderedKeys)
        {
            CancelAllOrders(key);
            if (!Portfolio.IsFlat(key))
            {
                CloseAllPositions(key);
            }
        }
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        PersistedState snapshot = new(
            _lastSyncedTs,
            _syncedBarCount,
            _barsSinceRebalance,
            _peakEquity,
            _throttled,
            _rebalanceEvents,
            _fundingUpdatesObserved,
            _fundingVetoes,
            _fundingDragScalings,
            _throttleEngagements,
            _deadbandSuppressedLegs,
            _longLegsTargeted,
            _shortLegsTargeted);
        return new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [StateKey] = JsonSerializer.SerializeToUtf8Bytes(snapshot),
        };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (!state.TryGetValue(StateKey, out byte[]? raw) || raw.Length == 0)
        {
            return;
        }

        PersistedState? stored = JsonSerializer.Deserialize<PersistedState>(raw);
        if (stored is null)
        {
            return;
        }

        _lastSyncedTs = stored.LastSyncedTs;
        _syncedBarCount = Math.Max(0, stored.SyncedBarCount);
        _barsSinceRebalance = Math.Max(0, stored.BarsSinceRebalance);
        _peakEquity = Math.Max(0m, stored.PeakEquity);
        _throttled = stored.Throttled;
        _rebalanceEvents = Math.Max(0, stored.RebalanceEvents);
        _fundingUpdatesObserved = Math.Max(0, stored.FundingUpdatesObserved);
        _fundingVetoes = Math.Max(0, stored.FundingVetoes);
        _fundingDragScalings = Math.Max(0, stored.FundingDragScalings);
        _throttleEngagements = Math.Max(0, stored.ThrottleEngagements);
        _deadbandSuppressedLegs = Math.Max(0, stored.DeadbandSuppressedLegs);
        _longLegsTargeted = Math.Max(0, stored.LongLegsTargeted);
        _shortLegsTargeted = Math.Max(0, stored.ShortLegsTargeted);
    }

    private bool AllContractsSyncedAt(long ts)
    {
        if (_orderedKeys.Count == 0)
        {
            return false;
        }

        foreach (MarketKey key in _orderedKeys)
        {
            if (_contracts[key].LastBarTs != ts)
            {
                return false;
            }
        }

        return true;
    }

    private void EvaluateSynchronizedBar()
    {
        decimal equity = ComputePortfolioEquity();
        if (equity <= 0m)
        {
            return;
        }

        if (equity > _peakEquity)
        {
            _peakEquity = equity;
        }

        decimal drawdownPct = _peakEquity > 0m ? Math.Max(0m, (_peakEquity - equity) / _peakEquity * 100m) : 0m;
        if (!_throttled && drawdownPct >= Config.DrawdownThrottlePct)
        {
            _throttled = true;
            _throttleEngagements++;
            Log.LogInformation(
                "Drawdown throttle ENGAGED at {Drawdown}% (peak={Peak}, equity={Equity})",
                drawdownPct.ToString("0.00", CultureInfo.InvariantCulture),
                _peakEquity.ToString("0.00", CultureInfo.InvariantCulture),
                equity.ToString("0.00", CultureInfo.InvariantCulture));
        }
        else if (_throttled && drawdownPct <= Config.DrawdownReleasePct)
        {
            _throttled = false;
            Log.LogInformation(
                "Drawdown throttle RELEASED at {Drawdown}%",
                drawdownPct.ToString("0.00", CultureInfo.InvariantCulture));
        }

        foreach (MarketKey key in _orderedKeys)
        {
            if (!_contracts[key].IsReady)
            {
                return;
            }
        }

        _barsSinceRebalance++;
        if (_rebalanceEvents > 0 && _barsSinceRebalance < Config.RebalanceBars)
        {
            return;
        }

        _barsSinceRebalance = 0;
        _rebalanceEvents++;

        // Step 1: Dual-horizon time-series trend + realized funding-carry crowding gate per contract.
        List<(MarketKey Key, int Direction, decimal CarryScale, decimal DailyVol)> active = [];
        foreach (MarketKey key in _orderedKeys)
        {
            ContractState c = _contracts[key];
            decimal dailyVol = Math.Max(c.ComputeDailyVolatility(_sqrtBarsPerDay), Config.MinDailyVolFloor);
            decimal slowRet = c.ComputeLookbackReturn();

            int direction = 0;
            if (c.LastClose > c.SlowEma.Value && c.FastEma.Value > c.SlowEma.Value && slowRet > 0m)
            {
                direction = 1;
            }
            else if (Config.AllowShorts && c.LastClose < c.SlowEma.Value && c.FastEma.Value < c.SlowEma.Value && slowRet < 0m)
            {
                direction = -1;
            }

            if (direction == 0)
            {
                continue;
            }

            decimal carryScale = 1m;
            if (Config.EnableFundingFilter && c.HasFunding)
            {
                // Positive adverseFunding means this direction PAYS funding (long paying +rate, or short paying -rate).
                decimal adverseFunding = direction * c.MeanFunding8h;
                if (adverseFunding > Config.MaxAdverseFunding8h)
                {
                    _fundingVetoes++;
                    continue;
                }

                if (adverseFunding > Config.FundingDragThreshold8h)
                {
                    carryScale = Config.FundingDragScale;
                    _fundingDragScalings++;
                }
            }

            active.Add((key, direction, carryScale, dailyVol));
        }

        // Step 2: Inverse-volatility parity + portfolio volatility targeting + leverage/drawdown caps.
        Dictionary<MarketKey, decimal> targetWeights = _orderedKeys.ToDictionary(k => k, _ => 0m);
        if (active.Count > 0)
        {
            decimal invVolSum = 0m;
            foreach (var leg in active)
            {
                invVolSum += leg.CarryScale / leg.DailyVol;
            }

            if (invVolSum > 0m)
            {
                // Conservative upper-bound portfolio daily vol (correlation = 1): sum(|w_i| * vol_i).
                decimal unitVol = 0m;
                foreach (var leg in active)
                {
                    decimal w = (leg.CarryScale / leg.DailyVol) / invVolSum;
                    unitVol += w * leg.DailyVol;
                }

                decimal grossTarget = Math.Min(
                    Config.MaxGrossLeverage,
                    Config.TargetDailyVol / Math.Max(unitVol, Config.MinDailyVolFloor));

                if (_throttled)
                {
                    grossTarget *= Config.ThrottleScale;
                }

                foreach (var leg in active)
                {
                    decimal rawAbsWeight = ((leg.CarryScale / leg.DailyVol) / invVolSum) * grossTarget;
                    decimal cappedAbsWeight = Math.Min(Config.MaxSingleAssetWeight, rawAbsWeight);
                    targetWeights[leg.Key] = leg.Direction * cappedAbsWeight;
                    if (leg.Direction > 0)
                    {
                        _longLegsTargeted++;
                    }
                    else
                    {
                        _shortLegsTargeted++;
                    }
                }
            }
        }

        ExecuteRebalance(equity, targetWeights);
    }

    private void ExecuteRebalance(decimal equity, Dictionary<MarketKey, decimal> targetWeights)
    {
        _pendingRiskReductions.Clear();
        _pendingOpenSignedNotionals.Clear();

        // Pass 1: Execute all risk-reducing orders (exits, trims, and the closing half of direction flips)
        // with reduceOnly: true first so margin is freed before opening or expanding legs.
        foreach (MarketKey key in _orderedKeys)
        {
            ContractState c = _contracts[key];
            if (c.LastClose <= 0m)
            {
                continue;
            }

            decimal currentQty = Portfolio.NetPosition(key);
            decimal currentWeight = (currentQty * c.LastClose) / equity;
            decimal targetWeight = targetWeights[key];

            bool sameDirection = (currentWeight > 0m && targetWeight > 0m) || (currentWeight < 0m && targetWeight < 0m);
            bool isFullExit = targetWeight == 0m && currentQty != 0m;
            bool isDirectionFlip = currentQty != 0m && targetWeight != 0m && !sameDirection;

            // Exits and direction flips always bypass the deadband; minor same-side weight drifts are suppressed.
            if (!isFullExit && !isDirectionFlip && Math.Abs(targetWeight - currentWeight) < Config.DeadbandWeight)
            {
                if (targetWeight != 0m || currentQty != 0m)
                {
                    _deadbandSuppressedLegs++;
                }

                continue;
            }

            if (isFullExit)
            {
                SubmitRiskReduction(c, currentQty, Math.Abs(currentQty));
            }
            else if (isDirectionFlip)
            {
                // Close entire existing leg first, then queue the new opposite-side leg for Pass 2.
                SubmitRiskReduction(c, currentQty, Math.Abs(currentQty));
                decimal openNotional = targetWeight * equity;
                if (Math.Abs(openNotional) >= Config.MinOrderNotional)
                {
                    _pendingOpenSignedNotionals[key] = openNotional;
                }
            }
            else if (sameDirection && Math.Abs(targetWeight) < Math.Abs(currentWeight))
            {
                decimal trimNotional = (Math.Abs(currentWeight) - Math.Abs(targetWeight)) * equity;
                if (trimNotional >= Config.MinOrderNotional)
                {
                    decimal trimQty = Math.Min(Math.Abs(currentQty), trimNotional / c.LastClose);
                    SubmitRiskReduction(c, currentQty, trimQty);
                }
            }
            else
            {
                decimal deltaNotional = (targetWeight - currentWeight) * equity;
                if (Math.Abs(deltaNotional) >= Config.MinOrderNotional)
                {
                    _pendingOpenSignedNotionals[key] = deltaNotional;
                }
            }
        }

        if (_pendingRiskReductions.Count == 0 && _pendingOpenSignedNotionals.Count > 0)
        {
            FlushPendingOpens();
        }
    }

    private void SubmitRiskReduction(ContractState contract, decimal currentSignedQty, decimal reduceAbsQty)
    {
        Quantity qty = RoundDownToIncrement(reduceAbsQty, contract.Instrument);
        if (qty.Value <= 0m)
        {
            return;
        }

        OrderSide closeSide = currentSignedQty > 0m ? OrderSide.Sell : OrderSide.Buy;
        Order order = OrderFactory.Market(contract.MarketKey, closeSide, qty, reduceOnly: true);
        _pendingRiskReductions.Add(order.ClientOrderId);
        SubmitOrder(order);
    }

    private void FlushPendingOpens()
    {
        if (_pendingOpenSignedNotionals.Count == 0 || _orderedKeys.Count == 0)
        {
            return;
        }

        Instrument firstInst = _contracts[_orderedKeys[0]].Instrument;
        Account? account = Cache.AccountForVenue(firstInst.Venue);
        decimal freeSettlement = account?.BalanceFree(firstInst.SettlementCurrency)?.Amount ?? 0m;
        if (freeSettlement <= 0m)
        {
            _pendingOpenSignedNotionals.Clear();
            return;
        }

        decimal totalMarginNeeded = 0m;
        foreach ((MarketKey key, decimal signedNotional) in _pendingOpenSignedNotionals)
        {
            Instrument inst = _contracts[key].Instrument;
            decimal leverage = account is MarginAccount margin ? margin.Leverage(key) : 1m;
            decimal effectiveRate = leverage > 0m ? Math.Max(inst.MarginInit, 1m / leverage) : 1m;
            totalMarginNeeded += Math.Abs(signedNotional) * (effectiveRate + Math.Max(0m, inst.TakerFee));
        }

        decimal usableMargin = freeSettlement * MarginSafetyBuffer;
        decimal scale = totalMarginNeeded > usableMargin && totalMarginNeeded > 0m
            ? usableMargin / totalMarginNeeded
            : 1m;

        List<(MarketKey Key, decimal SignedNotional)> batch = [];
        foreach (MarketKey key in _orderedKeys)
        {
            if (_pendingOpenSignedNotionals.TryGetValue(key, out decimal want))
            {
                batch.Add((key, want * scale));
            }
        }

        _pendingOpenSignedNotionals.Clear();

        foreach ((MarketKey key, decimal signedNotional) in batch)
        {
            if (Math.Abs(signedNotional) < Config.MinOrderNotional)
            {
                continue;
            }

            ContractState c = _contracts[key];
            if (c.LastClose <= 0m)
            {
                continue;
            }

            Quantity qty = RoundDownToIncrement(Math.Abs(signedNotional) / c.LastClose, c.Instrument);
            if (qty.Value <= 0m || qty.Value * c.LastClose < Config.MinOrderNotional)
            {
                continue;
            }

            OrderSide side = signedNotional > 0m ? OrderSide.Buy : OrderSide.Sell;
            SubmitOrder(OrderFactory.Market(key, side, qty));
        }
    }

    private decimal ComputePortfolioEquity()
    {
        if (_orderedKeys.Count == 0)
        {
            return 0m;
        }

        Instrument first = _contracts[_orderedKeys[0]].Instrument;
        Account? account = Cache.AccountForVenue(first.Venue);
        decimal walletTotal = account?.BalanceTotal(first.SettlementCurrency)?.Amount ?? 0m;
        decimal unrealized = 0m;

        foreach (MarketKey key in _orderedKeys)
        {
            ContractState c = _contracts[key];
            if (c.LastClose <= 0m)
            {
                continue;
            }

            Price mark = c.Instrument.MakePrice(c.LastClose);
            foreach (Position pos in Cache.PositionsOpen(marketKey: key, strategyId: StrategyId))
            {
                unrealized += pos.UnrealizedPnl(mark).Amount;
            }
        }

        return walletTotal + unrealized;
    }

    private static Quantity RoundDownToIncrement(decimal rawQty, Instrument instrument)
    {
        decimal step = instrument.SizeIncrement.Value;
        decimal floored = step > 0m ? Math.Floor(rawQty / step) * step : rawQty;
        if (floored < 0m)
        {
            floored = 0m;
        }

        if (instrument.MinQuantity is { } minQty && floored < minQty.Value)
        {
            return new Quantity(0m, instrument.SizePrecision);
        }

        return instrument.MakeQuantity(floored);
    }

    private sealed class ContractState
    {
        private readonly RollingWindow _closeWindow;
        private readonly RollingWindow _squaredReturns;
        private readonly RollingWindow _fundingRates;

        public ContractState(
            MarketKey key,
            CandleSeries series,
            Instrument instrument,
            int fastPeriod,
            int slowPeriod,
            int volatilityPeriod,
            int fundingWindow)
        {
            MarketKey = key;
            Series = series;
            Instrument = instrument;
            FastEma = new ExponentialMovingAverage(fastPeriod);
            SlowEma = new ExponentialMovingAverage(slowPeriod);
            _closeWindow = new RollingWindow(slowPeriod + 1);
            _squaredReturns = new RollingWindow(volatilityPeriod);
            _fundingRates = new RollingWindow(fundingWindow);
        }

        public MarketKey MarketKey { get; }

        public CandleSeries Series { get; }

        public Instrument Instrument { get; }

        public ExponentialMovingAverage FastEma { get; }

        public ExponentialMovingAverage SlowEma { get; }

        public long LastBarTs { get; private set; } = long.MinValue;

        public long LastFundingTs { get; private set; } = long.MinValue;

        public decimal LastClose { get; private set; }

        public bool HasFunding => _fundingRates.Count > 0;

        public decimal MeanFunding8h => _fundingRates.Count > 0 ? _fundingRates.Average : 0m;

        public bool IsReady => FastEma.IsInitialized && SlowEma.IsInitialized && _closeWindow.IsFull && _squaredReturns.IsFull;

        public void ObserveFunding(long ts, decimal rate)
        {
            if (ts <= LastFundingTs)
            {
                return;
            }

            _fundingRates.Add(rate);
            LastFundingTs = ts;
        }

        public void ObserveClosedBar(long ts, decimal close)
        {
            if (ts <= LastBarTs || close <= 0m)
            {
                return;
            }

            if (LastBarTs != long.MinValue && LastClose > 0m)
            {
                decimal ret = (close - LastClose) / LastClose;
                _squaredReturns.Add(ret * ret);
            }

            _closeWindow.Add(close);
            LastClose = close;
            LastBarTs = ts;
        }

        public decimal ComputeLookbackReturn()
        {
            if (!_closeWindow.IsFull || _closeWindow.Oldest <= 0m)
            {
                return 0m;
            }

            return (LastClose - _closeWindow.Oldest) / _closeWindow.Oldest;
        }

        public decimal ComputeDailyVolatility(decimal sqrtBarsPerDay)
        {
            if (!_squaredReturns.IsFull)
            {
                return 0m;
            }

            decimal meanSq = Math.Max(0m, _squaredReturns.Average);
            return DecimalMath.Sqrt(meanSq) * sqrtBarsPerDay;
        }
    }

    private sealed record PersistedState(
        long LastSyncedTs,
        int SyncedBarCount,
        int BarsSinceRebalance,
        decimal PeakEquity,
        bool Throttled,
        int RebalanceEvents,
        int FundingUpdatesObserved,
        int FundingVetoes,
        int FundingDragScalings,
        int ThrottleEngagements,
        int DeadbandSuppressedLegs,
        int LongLegsTargeted,
        int ShortLegsTargeted);
}
