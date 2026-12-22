using System.Globalization;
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

namespace BreadthVolParity.Strategy;

/// <summary>
/// Configuration for <see cref="BreadthVolParityRotation"/>: a multi-asset cross-sectional
/// momentum and volatility-parity rotation strategy with market-breadth crash protection,
/// fee-aware rebalance deadband hysteresis, and a restart-safe portfolio drawdown throttle.
/// </summary>
public sealed record BreadthVolParityConfig : StrategyConfig
{
    /// <summary>Closed candle series (one per liquid spot asset) kept synchronized on identical timestamps.</summary>
    public required IReadOnlyList<CandleSeries> CandleSeries { get; init; }

    /// <summary>Macro trend EMA and momentum lookback in bars (default 120 4h bars = 20 days).</summary>
    public int TrendPeriod { get; init; } = 120;

    /// <summary>Rolling realized-volatility lookback in bars (default 60 4h bars = 10 days).</summary>
    public int VolatilityPeriod { get; init; } = 60;

    /// <summary>Bars per calendar day used to annualize/scale bar volatility to daily units (6 for 4h bars).</summary>
    public int BarsPerDay { get; init; } = 6;

    /// <summary>Number of top risk-adjusted leaders held simultaneously when breadth is healthy.</summary>
    public int TopK { get; init; } = 3;

    /// <summary>Minimum fraction of universe assets in confirmed uptrend required to stay invested (below -> 100% quote cash).</summary>
    public decimal MinBreadth { get; init; } = 0.50m;

    /// <summary>Target daily portfolio volatility used for Moreira-Muir volatility scaling (0.035 = 3.5%/day).</summary>
    public decimal TargetDailyVol { get; init; } = 0.035m;

    /// <summary>Maximum total invested equity fraction across all assets (keeps a 5% cash reserve by default).</summary>
    public decimal MaxGrossExposure { get; init; } = 0.95m;

    /// <summary>Hard per-asset weight ceiling preventing single-coin concentration.</summary>
    public decimal MaxSingleAssetWeight { get; init; } = 0.40m;

    /// <summary>Minimum synchronized bars elapsed between scheduled rebalances (12 4h bars = 48h).</summary>
    public int RebalanceBars { get; init; } = 12;

    /// <summary>Weight-drift deadband suppressing small fee-burning trims/adds (0.05 = 5% of equity; exits to 0 bypass).</summary>
    public decimal DeadbandWeight { get; init; } = 0.05m;

    /// <summary>Portfolio mark-to-market drawdown (%) that engages the 50% exposure throttle.</summary>
    public decimal DrawdownThrottlePct { get; init; } = 8.0m;

    /// <summary>Portfolio drawdown (%) recovery level that releases the exposure throttle (hysteresis).</summary>
    public decimal DrawdownReleasePct { get; init; } = 4.0m;

    /// <summary>Gross exposure multiplier while the drawdown throttle is engaged.</summary>
    public decimal ThrottleScale { get; init; } = 0.50m;

    /// <summary>Minimum order notional in quote currency to avoid dust fills.</summary>
    public decimal MinOrderNotional { get; init; } = 25m;

    /// <summary>Floor on daily volatility preventing division instability in dead-flat markets.</summary>
    public decimal MinDailyVolFloor { get; init; } = 0.005m;

    /// <summary>Optional flag to flatten all open positions when <c>OnStop()</c> executes.</summary>
    public bool ClosePositionsOnStop { get; init; }
}

/// <summary>
/// Multi-asset cross-sectional volatility-parity momentum strategy using strictly fixed-point
/// <see cref="decimal"/> arithmetic (<see cref="DecimalMath.Sqrt"/>) and restart-safe state persistence.
/// </summary>
public sealed class BreadthVolParityRotation : Strategy<BreadthVolParityConfig>
{
    private const string StateKey = "breadth_vol_parity_state";
    private const decimal BuySafetyBuffer = 0.996m;

    private readonly Dictionary<MarketKey, AssetState> _assets = new();
    private readonly List<MarketKey> _orderedKeys = [];
    private readonly Dictionary<MarketKey, decimal> _pendingBuyNotionals = new();
    private readonly HashSet<ClientOrderId> _pendingRebalanceSells = new();
    private readonly decimal _sqrtBarsPerDay;

    private long _lastSyncedTs = long.MinValue;
    private int _syncedBarCount;
    private int _barsSinceRebalance;
    private decimal _peakEquity;
    private bool _throttled;
    private int _rebalanceEvents;
    private int _crashShieldTicks;
    private int _throttleEngagements;
    private int _deadbandSuppressedLegs;

    public BreadthVolParityRotation(BreadthVolParityConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.CandleSeries.Count == 0)
        {
            throw new ArgumentException("At least one candle series is required.", nameof(config));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(config.TrendPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.VolatilityPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.BarsPerDay, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.TopK, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.RebalanceBars, 1);
        if (config.MinBreadth < 0m || config.MinBreadth > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "MinBreadth must be within [0, 1].");
        }

        if (config.MaxGrossExposure <= 0m || config.MaxGrossExposure > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "MaxGrossExposure must be within (0, 1].");
        }

        if (config.MaxSingleAssetWeight <= 0m || config.MaxSingleAssetWeight > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "MaxSingleAssetWeight must be within (0, 1].");
        }

        if (config.TargetDailyVol <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "TargetDailyVol must be positive.");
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

    public int CrashShieldTicks => _crashShieldTicks;

    public int ThrottleEngagements => _throttleEngagements;

    public int DeadbandSuppressedLegs => _deadbandSuppressedLegs;

    public bool IsThrottled => _throttled;

    public decimal PeakEquity => _peakEquity;

    protected override void OnStart()
    {
        _assets.Clear();
        _orderedKeys.Clear();
        _pendingBuyNotionals.Clear();
        _pendingRebalanceSells.Clear();

        foreach (CandleSeries series in Config.CandleSeries)
        {
            Instrument? instrument = Cache.Instrument(series.MarketKey);
            if (instrument is null)
            {
                Log.LogError("Instrument {MarketKey} not found in cache; skipping subscription.", series.MarketKey);
                continue;
            }

            if (_assets.ContainsKey(series.MarketKey))
            {
                continue;
            }

            AssetState state = new(series.MarketKey, series, instrument, Config.TrendPeriod, Config.VolatilityPeriod);
            _assets[series.MarketKey] = state;
            _orderedKeys.Add(series.MarketKey);
            RegisterIndicatorForBars(series, state.TrendEma);
            SubscribeBars(series);
        }

        _orderedKeys.Sort((a, b) => string.Compare(a.Value, b.Value, StringComparison.Ordinal));
        Log.LogInformation(
            "BreadthVolParityRotation started with {Count} synchronized assets (trend={Trend}, vol={Vol}, topK={TopK}, minBreadth={Breadth}, reb={Reb} bars)",
            _orderedKeys.Count,
            Config.TrendPeriod,
            Config.VolatilityPeriod,
            Config.TopK,
            Config.MinBreadth.ToString("0.##", CultureInfo.InvariantCulture),
            Config.RebalanceBars);
    }

    protected override void OnBar(Bar bar)
    {
        // Ignore intrabar forming revisions so rolling returns and volatility only observe closed bars.
        if (bar.IsRevision || !_assets.TryGetValue(bar.CandleSeries.MarketKey, out AssetState? asset))
        {
            return;
        }

        long ts = bar.EventTime.Value;
        asset.ObserveClosedBar(ts, bar.Close.Value);

        // Multi-asset timestamp synchronization barrier: evaluate cross-section only once every subscribed
        // asset has closed the same bar timestamp, preventing stale-quote lookahead or partial-bar skew.
        if (ts <= _lastSyncedTs || !AllAssetsSyncedAt(ts))
        {
            return;
        }

        _lastSyncedTs = ts;
        _syncedBarCount++;
        EvaluateSynchronizedBar();
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (_pendingRebalanceSells.Remove(e.ClientOrderId) && _pendingRebalanceSells.Count == 0 && _pendingBuyNotionals.Count > 0)
        {
            FlushPendingBuys();
        }
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        if (_pendingRebalanceSells.Remove(e.ClientOrderId) && _pendingRebalanceSells.Count == 0 && _pendingBuyNotionals.Count > 0)
        {
            FlushPendingBuys();
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        if (_pendingRebalanceSells.Remove(e.ClientOrderId) && _pendingRebalanceSells.Count == 0 && _pendingBuyNotionals.Count > 0)
        {
            FlushPendingBuys();
        }
    }

    protected override void OnStop()
    {
        _pendingBuyNotionals.Clear();
        _pendingRebalanceSells.Clear();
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
            _crashShieldTicks,
            _throttleEngagements,
            _deadbandSuppressedLegs);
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
        _crashShieldTicks = Math.Max(0, stored.CrashShieldTicks);
        _throttleEngagements = Math.Max(0, stored.ThrottleEngagements);
        _deadbandSuppressedLegs = Math.Max(0, stored.DeadbandSuppressedLegs);
    }

    private bool AllAssetsSyncedAt(long ts)
    {
        if (_orderedKeys.Count == 0)
        {
            return false;
        }

        foreach (MarketKey key in _orderedKeys)
        {
            if (_assets[key].LastBarTs != ts)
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

        // Wait until every asset has filled both the trend and realized-volatility windows.
        foreach (MarketKey key in _orderedKeys)
        {
            if (!_assets[key].IsReady)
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

        // Step 1: Cross-sectional trend qualification, realized volatility, and risk-adjusted momentum score.
        List<(decimal Score, MarketKey Key, decimal DailyVol)> eligible = [];
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState a = _assets[key];
            decimal dailyVol = Math.Max(a.ComputeDailyVolatility(_sqrtBarsPerDay), Config.MinDailyVolFloor);
            decimal momentum = a.ComputeLookbackReturn();
            if (a.LastClose > a.TrendEma.Value && momentum > 0m)
            {
                eligible.Add((momentum / dailyVol, key, dailyVol));
            }
        }

        // Step 2: Cross-sectional breadth crash shield & Moreira-Muir volatility-parity target weights.
        Dictionary<MarketKey, decimal> targetWeights = _orderedKeys.ToDictionary(k => k, _ => 0m);
        decimal breadth = (decimal)eligible.Count / _orderedKeys.Count;
        if (breadth < Config.MinBreadth || eligible.Count == 0)
        {
            _crashShieldTicks++;
        }
        else
        {
            // Deterministic sort: descending score, tie-break by canonical MarketKey string.
            eligible.Sort((x, y) =>
            {
                int cmp = y.Score.CompareTo(x.Score);
                return cmp != 0 ? cmp : string.Compare(x.Key.Value, y.Key.Value, StringComparison.Ordinal);
            });

            int count = Math.Min(Config.TopK, eligible.Count);
            decimal invVolSum = 0m;
            for (int i = 0; i < count; i++)
            {
                invVolSum += 1m / eligible[i].DailyVol;
            }

            // Conservative upper-bound portfolio daily vol (correlation = 1): sum(rawWeight_i * vol_i) = count / invVolSum.
            decimal portfolioDailyVol = invVolSum > 0m ? count / invVolSum : Config.MinDailyVolFloor;
            decimal grossExposure = Math.Min(Config.MaxGrossExposure, Config.TargetDailyVol / Math.Max(portfolioDailyVol, Config.MinDailyVolFloor));
            if (_throttled)
            {
                grossExposure *= Config.ThrottleScale;
            }

            for (int i = 0; i < count; i++)
            {
                decimal rawWeight = (1m / eligible[i].DailyVol) / invVolSum;
                targetWeights[eligible[i].Key] = Math.Min(Config.MaxSingleAssetWeight, rawWeight * grossExposure);
            }
        }

        ExecuteRebalance(equity, targetWeights);
    }

    private void ExecuteRebalance(decimal equity, Dictionary<MarketKey, decimal> targetWeights)
    {
        _pendingBuyNotionals.Clear();
        _pendingRebalanceSells.Clear();

        // Pass 1: Execute sells/exits first so freed quote balance is available for incoming leaders.
        foreach (MarketKey key in _orderedKeys)
        {
            AssetState asset = _assets[key];
            decimal currentQty = Math.Max(0m, Portfolio.NetPosition(key));
            decimal currentNotional = currentQty * asset.LastClose;
            decimal currentWeight = equity > 0m ? currentNotional / equity : 0m;
            decimal targetWeight = targetWeights[key];

            // Full exits (targetWeight == 0) always execute; partial adjustments inside deadband are skipped.
            if (targetWeight > 0m && Math.Abs(targetWeight - currentWeight) < Config.DeadbandWeight)
            {
                _deadbandSuppressedLegs++;
                continue;
            }

            decimal deltaNotional = (targetWeight - currentWeight) * equity;
            if (targetWeight == 0m && currentQty > 0m)
            {
                Quantity qty = RoundDownToIncrement(currentQty, asset.Instrument);
                if (qty.Value > 0m)
                {
                    Order sell = OrderFactory.Market(key, OrderSide.Sell, qty, reduceOnly: true);
                    _pendingRebalanceSells.Add(sell.ClientOrderId);
                    SubmitOrder(sell);
                }
            }
            else if (deltaNotional <= -Config.MinOrderNotional && currentQty > 0m)
            {
                decimal rawSellQty = Math.Min(currentQty, (-deltaNotional) / asset.LastClose);
                Quantity qty = RoundDownToIncrement(rawSellQty, asset.Instrument);
                if (qty.Value > 0m && qty.Value * asset.LastClose >= Config.MinOrderNotional)
                {
                    Order sell = OrderFactory.Market(key, OrderSide.Sell, qty, reduceOnly: true);
                    _pendingRebalanceSells.Add(sell.ClientOrderId);
                    SubmitOrder(sell);
                }
            }
            else if (deltaNotional >= Config.MinOrderNotional)
            {
                _pendingBuyNotionals[key] = deltaNotional;
            }
        }

        // If all sells settled synchronously (or there were no sells), execute buys immediately;
        // otherwise OnOrderFilled flushes buys as soon as the final rebalance sell fills.
        if (_pendingRebalanceSells.Count == 0 && _pendingBuyNotionals.Count > 0)
        {
            FlushPendingBuys();
        }
    }

    private void FlushPendingBuys()
    {
        if (_pendingBuyNotionals.Count == 0 || _orderedKeys.Count == 0)
        {
            return;
        }

        Instrument firstInst = _assets[_orderedKeys[0]].Instrument;
        Account? account = Cache.AccountForVenue(firstInst.Venue);
        decimal freeQuote = account?.BalanceFree(firstInst.QuoteCurrency)?.Amount ?? 0m;
        if (freeQuote < Config.MinOrderNotional)
        {
            _pendingBuyNotionals.Clear();
            return;
        }

        // Scale down buys proportionally if total requested buys exceed spendable cash after taker fees.
        decimal totalWanted = 0m;
        decimal maxTakerFee = 0m;
        foreach ((MarketKey key, decimal want) in _pendingBuyNotionals)
        {
            totalWanted += want;
            maxTakerFee = Math.Max(maxTakerFee, Math.Max(0m, _assets[key].Instrument.TakerFee));
        }

        decimal spendable = freeQuote / (1m + maxTakerFee) * BuySafetyBuffer;
        decimal scale = totalWanted > spendable && totalWanted > 0m ? spendable / totalWanted : 1m;

        List<(MarketKey Key, decimal Notional)> orders = [];
        foreach (MarketKey key in _orderedKeys)
        {
            if (_pendingBuyNotionals.TryGetValue(key, out decimal want))
            {
                orders.Add((key, want * scale));
            }
        }

        _pendingBuyNotionals.Clear();

        foreach ((MarketKey key, decimal notional) in orders)
        {
            if (notional < Config.MinOrderNotional)
            {
                continue;
            }

            AssetState asset = _assets[key];
            if (asset.LastClose <= 0m)
            {
                continue;
            }

            Quantity qty = RoundDownToIncrement(notional / asset.LastClose, asset.Instrument);
            if (qty.Value > 0m && qty.Value * asset.LastClose >= Config.MinOrderNotional)
            {
                SubmitOrder(OrderFactory.Market(key, OrderSide.Buy, qty));
            }
        }
    }

    private decimal ComputePortfolioEquity()
    {
        if (_orderedKeys.Count == 0)
        {
            return 0m;
        }

        Instrument first = _assets[_orderedKeys[0]].Instrument;
        Account? account = Cache.AccountForVenue(first.Venue);
        decimal quoteTotal = account?.BalanceTotal(first.QuoteCurrency)?.Amount ?? 0m;
        decimal holdingsValue = 0m;
        foreach (MarketKey key in _orderedKeys)
        {
            decimal qty = Portfolio.NetPosition(key);
            if (qty != 0m)
            {
                holdingsValue += qty * _assets[key].LastClose;
            }
        }

        return quoteTotal + holdingsValue;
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

    private sealed class AssetState
    {
        private readonly RollingWindow _closeWindow;
        private readonly RollingWindow _squaredReturns;

        public AssetState(MarketKey key, CandleSeries series, Instrument instrument, int trendPeriod, int volatilityPeriod)
        {
            MarketKey = key;
            Series = series;
            Instrument = instrument;
            TrendEma = new ExponentialMovingAverage(trendPeriod);
            _closeWindow = new RollingWindow(trendPeriod + 1);
            _squaredReturns = new RollingWindow(volatilityPeriod);
        }

        public MarketKey MarketKey { get; }

        public CandleSeries Series { get; }

        public Instrument Instrument { get; }

        public ExponentialMovingAverage TrendEma { get; }

        public long LastBarTs { get; private set; } = long.MinValue;

        public decimal LastClose { get; private set; }

        public bool IsReady => TrendEma.IsInitialized && _closeWindow.IsFull && _squaredReturns.IsFull;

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
        int CrashShieldTicks,
        int ThrottleEngagements,
        int DeadbandSuppressedLegs);
}
