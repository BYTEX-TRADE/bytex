using System.Globalization;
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

namespace Kangmochi.PathGuardedBracket;

/// <summary>
/// Active 1h volatility-regime breakout strategy using venue-native OTO/OCO StopLimit brackets
/// guarded by independently toggleable causal P75 intrabar path-fragility and single-bar volume budget checks.
/// </summary>
public sealed class PathGuardedBracketStrategy : Strategy<PathGuardedBracketConfig>
{
    private readonly ExponentialMovingAverage _trendEma;
    private readonly AverageTrueRange _fastAtr;
    private readonly AverageTrueRange _slowAtr;
    private readonly Queue<decimal> _recentHighs = new();
    private readonly Queue<decimal> _recentRanges = new();
    private readonly Queue<decimal> _shockRanges = new();
    private readonly Queue<decimal> _recentVolumes = new();

    private Instrument? _instrument;
    private int _barIndex;
    private int? _entryPlacedBar;
    private int? _positionOpenedBar;
    private decimal _peakEquity;
    private bool _drawdownHalted;

    public PathGuardedBracketStrategy(PathGuardedBracketConfig config)
        : base(ValidateConfig(config))
    {
        _trendEma = new ExponentialMovingAverage(config.TrendEmaPeriod);
        _fastAtr = new AverageTrueRange(config.FastAtrPeriod);
        _slowAtr = new AverageTrueRange(config.SlowAtrPeriod);
    }

    public int SetupsConsidered { get; private set; }

    public int BracketsSubmitted { get; private set; }

    public int WidenedByRangeGuard { get; private set; }

    public int SkippedByRangeGate { get; private set; }

    public int SkippedByZeroVolume { get; private set; }

    public int CappedByVolumeGuard { get; private set; }

    public int PartialEntriesCanceled { get; private set; }

    public int ExpiredEntries { get; private set; }

    public int TimeStoppedPositions { get; private set; }

    public int DrawdownHaltedBars { get; private set; }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found in cache; strategy will remain idle.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _trendEma);
        RegisterIndicatorForBars(Config.CandleSeries, _fastAtr);
        RegisterIndicatorForBars(Config.CandleSeries, _slowAtr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _trendEma.Reset();
        _fastAtr.Reset();
        _slowAtr.Reset();
        _recentHighs.Clear();
        _recentRanges.Clear();
        _shockRanges.Clear();
        _recentVolumes.Clear();
        _barIndex = 0;
        _entryPlacedBar = null;
        _positionOpenedBar = null;
        _peakEquity = 0m;
        _drawdownHalted = false;
        SetupsConsidered = 0;
        BracketsSubmitted = 0;
        WidenedByRangeGuard = 0;
        SkippedByRangeGate = 0;
        SkippedByZeroVolume = 0;
        CappedByVolumeGuard = 0;
        PartialEntriesCanceled = 0;
        ExpiredEntries = 0;
        TimeStoppedPositions = 0;
        DrawdownHaltedBars = 0;
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || bar.IsRevision)
        {
            return;
        }

        _barIndex++;
        decimal close = bar.Close.Value;
        decimal high = bar.High.Value;
        decimal low = bar.Low.Value;
        decimal range = high - low;
        decimal volume = bar.Volume.Value;

        // Strictly causal rolling history updated only on closed, non-revision bars.
        EnqueueBounded(_recentHighs, high, Config.BreakoutLookback);
        EnqueueBounded(_recentRanges, range, Config.ContextWindow);
        EnqueueBounded(_shockRanges, range, Config.RecentShockWindow);
        EnqueueBounded(_recentVolumes, volume, Config.ContextWindow);

        decimal equity = ComputeEquity(close);
        if (equity > _peakEquity)
        {
            _peakEquity = equity;
        }

        if (_peakEquity > 0m && (_peakEquity - equity) / _peakEquity >= Config.MaxDrawdownFraction)
        {
            _drawdownHalted = true;
        }

        bool isFlat = Portfolio.IsFlat(Config.MarketKey);
        IReadOnlyList<Order> openOrders = Cache.OrdersOpen(marketKey: Config.MarketKey, strategyId: StrategyId);

        // 1. Manage open position: enforce OTO entry closure (never leave a partial fill unprotected) & time-stop.
        if (!isFlat)
        {
            foreach (Order open in openOrders)
            {
                if (open.Contingency == ContingencyType.Oto && open.IsOpen && open.FilledQuantity.Value > 0m)
                {
                    CancelOrder(open);
                    PartialEntriesCanceled++;
                }
            }

            _entryPlacedBar = null;
            _positionOpenedBar ??= _barIndex;
            if (_barIndex - _positionOpenedBar.Value >= Config.MaxHoldBars)
            {
                CancelAllOrders(Config.MarketKey);
                CloseAllPositions(Config.MarketKey);
                TimeStoppedPositions++;
                _positionOpenedBar = null;
            }

            return;
        }

        _positionOpenedBar = null;

        // 2. Expire stale unfilled resting entries.
        if (openOrders.Count > 0)
        {
            if (_entryPlacedBar is { } placed && _barIndex - placed >= Config.EntryExpiryBars)
            {
                CancelAllOrders(Config.MarketKey);
                ExpiredEntries++;
                _entryPlacedBar = null;
            }

            return;
        }

        _entryPlacedBar = null;

        // 3. Wait for full indicator and context warm-up.
        if (!_trendEma.IsInitialized || !_fastAtr.IsInitialized || !_slowAtr.IsInitialized)
        {
            return;
        }

        if (_recentHighs.Count < Config.BreakoutLookback || _recentRanges.Count < Config.ContextWindow)
        {
            return;
        }

        if (_drawdownHalted)
        {
            DrawdownHaltedBars++;
            return;
        }

        decimal fastAtr = _fastAtr.Value;
        decimal slowAtr = _slowAtr.Value;
        if (fastAtr <= 0m || slowAtr <= 0m)
        {
            return;
        }

        // 4. Signal: Bullish tactical trend + non-blowoff volatility regime.
        if (close <= _trendEma.Value)
        {
            return;
        }

        decimal compressionRatio = fastAtr / slowAtr;
        if (compressionRatio > Config.CompressionRatioMax)
        {
            return;
        }

        decimal breakoutHigh = MaxOf(_recentHighs);
        decimal tick = _instrument.PriceIncrement.Value;

        decimal rawTrigger = Math.Max(breakoutHigh + (fastAtr * Config.EntryBufferAtr), close + (tick * 2m));
        decimal trigger = CeilToIncrement(rawTrigger, tick);
        decimal limitCap = CeilToIncrement(trigger + (fastAtr * Config.EntryLimitCapAtr), tick);
        if (limitCap < trigger)
        {
            limitCap = trigger;
        }

        decimal stopDist = fastAtr * Config.StopAtrMultiple;
        decimal targetDist = fastAtr * Config.TargetAtrMultiple;

        SetupsConsidered++;

        // 5. Guard 1 (Causal Adaptive Range-Floor Intrabar Fragility Guard).
        // Ensures the stop leg sits outside recent single-bar volatility shocks while scaling position size down
        // via worst-case risk sizing (limitCap - stopLoss) to keep dollar risk per trade constant.
        if (Config.EnableRangeFragilityGate)
        {
            decimal recentShockRange = MaxOf(_shockRanges);
            decimal recentMedianRange = QuantileOf(_recentRanges, 0.50m);
            decimal floorFromShock = recentShockRange * Config.MinStopToRecentShockRange;
            decimal floorFromMedian = recentMedianRange * Config.MinStopToMedianRange;
            decimal guardedStopDist = Math.Max(stopDist, Math.Max(floorFromShock, floorFromMedian));

            if (guardedStopDist > trigger * Config.MaxGuardedStopFraction)
            {
                SkippedByRangeGate++;
                return;
            }

            if (guardedStopDist > stopDist)
            {
                decimal rrRatio = Config.TargetAtrMultiple / Config.StopAtrMultiple;
                stopDist = guardedStopDist;
                targetDist = Math.Max(targetDist, stopDist * rrRatio);
                WidenedByRangeGuard++;
            }
        }

        decimal stopLoss = FloorToIncrement(trigger - stopDist, tick);
        decimal takeProfit = CeilToIncrement(trigger + targetDist, tick);

        if (stopLoss <= tick || takeProfit <= limitCap || trigger <= close)
        {
            return;
        }

        // 6. Risk-based position sizing using worst-case entry price (limitCap - stopLoss).
        decimal qtyDecimal;
        if (Config.FixedQuantityOverride is { } fixedQty)
        {
            qtyDecimal = fixedQty;
        }
        else
        {
            decimal worstCaseRiskPerUnit = limitCap - stopLoss;
            if (worstCaseRiskPerUnit <= 0m || equity <= 0m)
            {
                return;
            }

            decimal freeQuote = FreeQuoteBalance();
            decimal riskQty = (equity * Config.RiskPerTradeFraction) / worstCaseRiskPerUnit;
            decimal notionalQty = (equity * Config.MaxNotionalFraction) / limitCap;
            decimal feeBuffer = 1m + Math.Max(_instrument.TakerFee, _instrument.MakerFee) + 0.002m;
            decimal affordableQty = freeQuote / (limitCap * feeBuffer);
            qtyDecimal = Math.Min(riskQty, Math.Min(notionalQty, affordableQty));
        }

        // 7. Guard 2 (Causal Single-Bar Volume Budget Cap).
        if (Config.EnableVolumeBudgetCap)
        {
            decimal medianVol = QuantileOf(_recentVolumes, 0.50m);
            if (medianVol <= 0m)
            {
                SkippedByZeroVolume++;
                return;
            }

            decimal volCap = medianVol * Config.MaxBarVolumeFraction;
            if (qtyDecimal > volCap)
            {
                qtyDecimal = volCap;
                CappedByVolumeGuard++;
            }
        }

        decimal sizeStep = _instrument.SizeIncrement.Value;
        decimal roundedQty = FloorToIncrement(qtyDecimal, sizeStep);
        decimal minQty = _instrument.MinQuantity?.Value ?? sizeStep;
        if (roundedQty < minQty)
        {
            return;
        }

        Quantity quantity = _instrument.MakeQuantity(roundedQty);
        Price entryPx = _instrument.MakePrice(limitCap);
        Price entryTriggerPx = _instrument.MakePrice(trigger);
        Price slPx = _instrument.MakePrice(stopLoss);
        Price tpPx = _instrument.MakePrice(takeProfit);

        OrderList bracket = OrderFactory.BracketOrder(
            marketKey: Config.MarketKey,
            side: OrderSide.Buy,
            quantity: quantity,
            stopLossTrigger: slPx,
            takeProfitPrice: tpPx,
            entryPrice: entryPx,
            entryTriggerPrice: entryTriggerPx,
            entryType: OrderType.StopLimit,
            stopLossType: OrderType.StopMarket,
            takeProfitType: OrderType.Limit,
            takeProfitPostOnly: false);

        SubmitOrderList(bracket);
        BracketsSubmitted++;
        _entryPlacedBar = _barIndex;
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        // Critical OTO protection invariant: if a resting OTO entry is partially filled (e.g., under BarVolumeShare),
        // cancel the unfilled remainder immediately so SimulatedExchange.HandleContingencyOnClose activates and
        // resizes the linked OCO Stop-Loss and Take-Profit legs to the exact filled quantity.
        Order? order = Cache.Order(e.ClientOrderId);
        if (order is not null &&
            order.Contingency == ContingencyType.Oto &&
            order.Status == OrderStatus.PartiallyFilled)
        {
            CancelOrder(order);
            PartialEntriesCanceled++;
        }
    }

    protected override void OnPositionOpened(PositionOpened e) => _positionOpenedBar = _barIndex;

    protected override void OnPositionClosed(PositionClosed e) => _positionOpenedBar = null;

    protected override void OnOrderRejected(OrderRejected e)
    {
        Log.LogWarning("Order {OrderId} rejected: {Reason}", e.ClientOrderId, e.Reason);
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            CloseAllPositions(Config.MarketKey);
        }
    }

    private decimal ComputeEquity(decimal markPrice)
    {
        if (_instrument is null)
        {
            return 0m;
        }

        Account? account = Portfolio.Account(_instrument.Venue);
        if (account is null)
        {
            return 0m;
        }

        decimal quoteTotal = account.Balances.TryGetValue(_instrument.QuoteCurrency, out AccountBalance? qBal)
            ? qBal.Total.Amount
            : 0m;
        decimal baseTotal = _instrument.BaseCurrency is { } baseCur && account.Balances.TryGetValue(baseCur, out AccountBalance? bBal)
            ? bBal.Total.Amount
            : 0m;
        return quoteTotal + (baseTotal * markPrice);
    }

    private decimal FreeQuoteBalance()
    {
        if (_instrument is null)
        {
            return 0m;
        }

        Account? account = Portfolio.Account(_instrument.Venue);
        if (account is null)
        {
            return 0m;
        }

        return account.Balances.TryGetValue(_instrument.QuoteCurrency, out AccountBalance? qBal)
            ? qBal.Free.Amount
            : 0m;
    }

    private static void EnqueueBounded(Queue<decimal> queue, decimal value, int capacity)
    {
        queue.Enqueue(value);
        while (queue.Count > capacity)
        {
            queue.Dequeue();
        }
    }

    private static decimal MaxOf(Queue<decimal> values)
    {
        decimal max = decimal.MinValue;
        foreach (decimal v in values)
        {
            if (v > max)
            {
                max = v;
            }
        }

        return max;
    }

    /// <summary>
    /// Exact decimal linear-interpolated quantile over a small rolling window.
    /// </summary>
    private static decimal QuantileOf(Queue<decimal> values, decimal p)
    {
        if (values.Count == 0)
        {
            return 0m;
        }

        decimal[] sorted = values.ToArray();
        Array.Sort(sorted);
        if (sorted.Length == 1)
        {
            return sorted[0];
        }

        decimal rank = p * (sorted.Length - 1);
        int low = (int)Math.Floor(rank);
        int high = (int)Math.Ceiling(rank);
        decimal frac = rank - low;
        return sorted[low] + ((sorted[high] - sorted[low]) * frac);
    }

    private static decimal CeilToIncrement(decimal value, decimal increment) =>
        increment <= 0m ? value : Math.Ceiling(value / increment) * increment;

    private static decimal FloorToIncrement(decimal value, decimal increment) =>
        increment <= 0m ? value : Math.Floor(value / increment) * increment;

    private static PathGuardedBracketConfig ValidateConfig(PathGuardedBracketConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.CandleSeries.MarketKey != config.MarketKey)
        {
            throw new ArgumentException(
                $"CandleSeries market {config.CandleSeries.MarketKey} does not match strategy MarketKey {config.MarketKey}.",
                nameof(config));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(config.TrendEmaPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.FastAtrPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.SlowAtrPeriod, config.FastAtrPeriod);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.CompressionRatioMax, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.BreakoutLookback, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.ContextWindow, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.RecentShockWindow, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.RecentShockWindow, config.ContextWindow);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.StopAtrMultiple, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.TargetAtrMultiple, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.RiskPerTradeFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.RiskPerTradeFraction, 1m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MaxNotionalFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.MaxNotionalFraction, 1m);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.EntryExpiryBars, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MaxHoldBars, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MaxDrawdownFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.MaxDrawdownFraction, 1m);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MinStopToRecentShockRange, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MinStopToMedianRange, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MaxGuardedStopFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(config.MaxGuardedStopFraction, 1m);
        return config;
    }

    public string DiagnosticSummary() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"setups={SetupsConsidered} submitted={BracketsSubmitted} widenedRange={WidenedByRangeGuard} skippedRange={SkippedByRangeGate} skippedZeroVol={SkippedByZeroVolume} cappedVol={CappedByVolumeGuard} partialCanceled={PartialEntriesCanceled} expired={ExpiredEntries} timeStopped={TimeStoppedPositions} ddHaltedBars={DrawdownHaltedBars}");
}
