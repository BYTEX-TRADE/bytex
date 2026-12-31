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

namespace Renxlice.VpinKellyGuard;

/// <summary>
/// VPIN-Gated Passive Liquidity Provision &amp; Drawdown-Constrained Fractional-Kelly Strategy.
/// <para>
/// Posts passive limit bids during uninformed mean-reversion pullbacks, cancels resting bids
/// when volume-clock order-flow toxicity (VPIN) spikes, protects open positions with resting
/// maker take-profit + stop-loss orders plus VPIN panic flattening, and sizes every position
/// via Bayesian-prior fractional Kelly with an equity drawdown governor — strictly in fixed-point
/// <see cref="decimal"/> arithmetic.
/// </para>
/// </summary>
public sealed class VpinKellyGuardStrategy : Strategy<VpinKellyConfig>
{
    private readonly ExponentialMovingAverage _trendEma;
    private readonly AverageTrueRange _atr;
    private readonly BollingerBands _bands;
    private readonly VpinVolumeClock _vpin;
    private readonly CostEdgeGate _costGate;
    private readonly DrawdownConstrainedKellySizer _sizer;

    private Instrument? _instrument;
    private ClientOrderId? _restingEntryId;
    private ClientOrderId? _restingTpId;
    private ClientOrderId? _restingSlId;
    private decimal _entryStopPrice;
    private int _restingEntryAge;
    private int _barsHeld;
    private bool _exitInFlight;
    private bool _entryInFlight;

    public VpinKellyGuardStrategy(VpinKellyConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();

        _trendEma = new ExponentialMovingAverage(config.TrendEmaPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _bands = new BollingerBands(config.MeanPeriod, config.EntryZScore);
        _vpin = new VpinVolumeClock(
            config.VpinBucketVolume,
            config.VpinWindowBuckets,
            config.VpinBvcSteepness,
            config.VpinRecentBuckets);
        _costGate = new CostEdgeGate(config.RoundTripCostBps, config.MinEdgeToCostRatio);
        _sizer = new DrawdownConstrainedKellySizer(
            windowTrades: config.KellyWindowTrades,
            kellyFraction: config.KellyFraction,
            minRiskFraction: config.MinRiskFraction,
            maxRiskFraction: config.MaxRiskFraction,
            priorWinRate: config.PriorWinRate,
            priorPayoffRatio: config.PriorPayoffRatio,
            priorWeight: config.PriorWeight,
            drawdownThrottleCap: config.DrawdownThrottleCap,
            drawdownMinScale: config.DrawdownMinScale,
            hardMaxDrawdown: config.HardMaxDrawdown,
            maxConsecutiveLosses: config.MaxConsecutiveLosses,
            cooldownBars: config.CooldownBars);
    }

    public long BarsProcessed { get; private set; }

    public long EntrySignalsDetected { get; private set; }

    public long VpinBlockedEntries { get; private set; }

    public long VpinCanceledRestingBids { get; private set; }

    public long StaleRestingBidsCanceled { get; private set; }

    public long CostBlockedEntries => _costGate.BlockedCount;

    public long VpinEmergencyExits { get; private set; }

    public long StopLossExits { get; private set; }

    public long MeanRevertExits { get; private set; }

    public long TimeStopExits { get; private set; }

    public decimal LastVpin => _vpin.Value;

    public decimal LastDrawdown => _sizer.CurrentDrawdown;

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found in cache. Strategy will remain idle.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _trendEma);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _bands);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        BarsProcessed++;
        decimal currentAtr = _atr.IsInitialized ? _atr.Value : 0m;
        _vpin.Update(bar, currentAtr);
        _sizer.OnBarTick();

        decimal close = bar.Close.Value;
        decimal equity = EstimateMarkToMarketEquity(close);
        if (equity > 0m)
        {
            _sizer.UpdateEquity(equity);
        }

        if (!_trendEma.IsInitialized || !_atr.IsInitialized || !_bands.IsInitialized)
        {
            return;
        }

        if ((Config.EnableVpinGate || Config.EnableVpinEmergencyExit) && !_vpin.IsInitialized)
        {
            return;
        }

        bool isLong = Portfolio.IsNetLong(Config.MarketKey);
        if (isLong)
        {
            _barsHeld++;
            EvaluateOpenPositionExits(bar, close);
            return;
        }

        // Manage any resting passive limit entry bid before considering a new signal.
        if (_restingEntryId is { } restingId)
        {
            Order? resting = Cache.Order(restingId);
            if (resting is { IsOpen: true })
            {
                _restingEntryAge++;

                // Adverse-selection defense: pull resting bid immediately if toxic order flow arrives.
                if (Config.EnableVpinGate && _vpin.IsInitialized && _vpin.Value >= Config.VpinEntryCeiling)
                {
                    VpinCanceledRestingBids++;
                    CancelOrder(resting);
                    _restingEntryId = null;
                    _entryInFlight = false;
                    return;
                }

                if (_restingEntryAge >= Config.EntryOrderTtlBars)
                {
                    StaleRestingBidsCanceled++;
                    CancelOrder(resting);
                    _restingEntryId = null;
                    _entryInFlight = false;
                    return;
                }

                return;
            }

            _restingEntryId = null;
            _entryInFlight = false;
        }

        if (!Portfolio.IsFlat(Config.MarketKey) || _entryInFlight || _exitInFlight)
        {
            return;
        }

        if (Cache.OrdersOpen(marketKey: Config.MarketKey, strategyId: StrategyId).Count > 0)
        {
            return;
        }

        EvaluateLongEntry(close, equity);
    }

    private void EvaluateOpenPositionExits(Bar bar, decimal close)
    {
        if (_exitInFlight)
        {
            return;
        }

        // Priority 1: Adverse toxic order-flow panic flatten.
        if (Config.EnableVpinEmergencyExit
            && _vpin.IsInitialized
            && _vpin.Value >= Config.VpinPanicThreshold
            && _vpin.RecentSignedFlow <= -Config.VpinAdverseFlowMin)
        {
            VpinEmergencyExits++;
            CancelWorkingExitOrders();
            FlattenPosition("VPIN_PANIC_EXIT");
            return;
        }

        // Priority 2: Fallback bar-level exits when passive bracket exits are disabled.
        if (!Config.UsePassiveLimitExecution)
        {
            if (_entryStopPrice > 0m && (bar.Low.Value <= _entryStopPrice || close <= _entryStopPrice))
            {
                StopLossExits++;
                FlattenPosition("STOP_LOSS");
                return;
            }

            decimal bandStdDev = (_bands.Upper - _bands.Middle) / Config.EntryZScore;
            decimal targetPrice = _bands.Middle + (Config.ExitZScore * bandStdDev);
            if (close >= targetPrice)
            {
                MeanRevertExits++;
                FlattenPosition("MEAN_REVERT_TP");
                return;
            }
        }

        // Priority 3: Stale trade time-stop.
        if (_barsHeld >= Config.MaxHoldingBars)
        {
            TimeStopExits++;
            CancelWorkingExitOrders();
            FlattenPosition("TIME_STOP");
        }
    }

    private void EvaluateLongEntry(decimal close, decimal equity)
    {
        if (_instrument is null || equity <= 0m)
        {
            return;
        }

        // Structural regime filter: avoid buying falling knives far below macro trend EMA.
        decimal trendFloor = _trendEma.Value * (1m - Config.TrendTolerancePercent);
        if (close < trendFloor)
        {
            return;
        }

        // Mean-reversion pullback signal below lower z-band.
        if (close > _bands.Lower)
        {
            return;
        }

        EntrySignalsDetected++;

        // Gate 1: Volume-clock VPIN toxic-flow guard.
        if (Config.EnableVpinGate && _vpin.Value >= Config.VpinEntryCeiling)
        {
            VpinBlockedEntries++;
            return;
        }

        decimal entryPrice = Config.UsePassiveLimitExecution
            ? close - (Config.PassiveBidAtrOffset * _atr.Value)
            : close;
        if (entryPrice <= 0m)
        {
            return;
        }

        decimal bandStdDev = (_bands.Upper - _bands.Middle) / Config.EntryZScore;
        decimal meanTarget = _bands.Middle + (Config.ExitZScore * bandStdDev);
        decimal atrTarget = entryPrice + (Config.TakeProfitAtrMultiple * _atr.Value);
        decimal targetPrice = Config.UsePassiveLimitExecution
            ? Math.Max(meanTarget, atrTarget)
            : meanTarget;

        if (targetPrice <= entryPrice)
        {
            return;
        }

        // Gate 2: Microstructure cost-to-edge hurdle against expected reversion target.
        if (Config.EnableCostEdgeGate && !_costGate.AllowsEntry(entryPrice, targetPrice))
        {
            return;
        }

        // Gate 3: Drawdown-constrained fractional Kelly volatility-normalized sizing.
        decimal stopDistance = _atr.Value * Config.StopAtrMultiple;
        if (stopDistance <= 0m)
        {
            return;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        decimal freeQuote = account?.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? 0m;
        if (freeQuote <= 0m)
        {
            return;
        }

        decimal rawQty = _sizer.ComputeOrderQuantity(
            freeQuoteBalance: freeQuote,
            totalEquity: equity,
            entryPrice: entryPrice,
            stopDistance: stopDistance,
            maxNotionalFraction: Config.MaxNotionalFraction,
            enableKelly: Config.EnableKellySizing,
            enableDrawdownGovernor: Config.EnableDrawdownGovernor,
            fixedRiskFraction: Config.FixedRiskFraction);

        if (rawQty <= 0m)
        {
            return;
        }

        Quantity orderQty = _instrument.MakeQuantity(rawQty);
        if (orderQty.Value <= 0m)
        {
            return;
        }

        if (_instrument.MinQuantity is { } minQty && orderQty.Value < minQty.Value)
        {
            return;
        }

        if (_instrument.MaxQuantity is { } maxQty && orderQty.Value > maxQty.Value)
        {
            orderQty = _instrument.MakeQuantity(maxQty.Value);
        }

        if (_instrument.MinNotional is { } minNotional && (orderQty.Value * entryPrice) < minNotional.Amount)
        {
            return;
        }

        _entryStopPrice = entryPrice - stopDistance;
        _barsHeld = 0;
        _restingEntryAge = 0;
        _entryInFlight = true;

        if (Config.UsePassiveLimitExecution)
        {
            Price limitPx = _instrument.MakePrice(entryPrice);
            LimitOrder bid = OrderFactory.Limit(
                Config.MarketKey,
                OrderSide.Buy,
                orderQty,
                limitPx,
                timeInForce: TimeInForce.Gtc,
                tags: ["VPIN_PASSIVE_BID"]);
            _restingEntryId = bid.ClientOrderId;
            SubmitOrder(bid);
        }
        else
        {
            MarketOrder order = OrderFactory.Market(
                Config.MarketKey,
                OrderSide.Buy,
                orderQty,
                tags: ["VPIN_MARKET_ENTRY"]);
            SubmitOrder(order);
        }
    }

    private void PlaceProtectiveExitsAfterFill(decimal fillPrice)
    {
        if (_instrument is null || !Config.UsePassiveLimitExecution)
        {
            return;
        }

        decimal netPos = Portfolio.NetPosition(Config.MarketKey);
        if (netPos <= 0m)
        {
            return;
        }

        Quantity posQty = _instrument.MakeQuantity(netPos);
        if (posQty.Value <= 0m)
        {
            return;
        }

        CancelWorkingExitOrders();

        decimal atr = _atr.IsInitialized ? _atr.Value : fillPrice * 0.004m;
        decimal stopDistance = atr * Config.StopAtrMultiple;
        decimal stopLevel = fillPrice - stopDistance;

        decimal bandStdDev = (_bands.Upper - _bands.Middle) / Config.EntryZScore;
        decimal meanTarget = _bands.Middle + (Config.ExitZScore * bandStdDev);
        decimal atrTarget = fillPrice + (atr * Config.TakeProfitAtrMultiple);
        decimal tpLevel = Math.Max(meanTarget, atrTarget);

        _entryStopPrice = stopLevel;

        if (tpLevel > fillPrice)
        {
            LimitOrder tpOrder = OrderFactory.Limit(
                Config.MarketKey,
                OrderSide.Sell,
                posQty,
                _instrument.MakePrice(tpLevel),
                timeInForce: TimeInForce.Gtc,
                reduceOnly: true,
                tags: ["MEAN_REVERT_TP"]);
            _restingTpId = tpOrder.ClientOrderId;
            SubmitOrder(tpOrder);
        }

        if (stopLevel > 0m && stopLevel < fillPrice)
        {
            StopMarketOrder slOrder = OrderFactory.StopMarket(
                Config.MarketKey,
                OrderSide.Sell,
                posQty,
                _instrument.MakePrice(stopLevel),
                timeInForce: TimeInForce.Gtc,
                reduceOnly: true,
                tags: ["STOP_LOSS"]);
            _restingSlId = slOrder.ClientOrderId;
            SubmitOrder(slOrder);
        }
    }

    private void CancelWorkingExitOrders()
    {
        if (_restingTpId is { } tpId && Cache.Order(tpId) is { IsOpen: true } tpOrder)
        {
            CancelOrder(tpOrder);
        }

        if (_restingSlId is { } slId && Cache.Order(slId) is { IsOpen: true } slOrder)
        {
            CancelOrder(slOrder);
        }

        _restingTpId = null;
        _restingSlId = null;
    }

    private void FlattenPosition(string reasonTag)
    {
        if (_instrument is null)
        {
            return;
        }

        decimal netPos = Portfolio.NetPosition(Config.MarketKey);
        if (netPos <= 0m)
        {
            return;
        }

        Quantity closeQty = _instrument.MakeQuantity(netPos);
        if (closeQty.Value <= 0m)
        {
            return;
        }

        _exitInFlight = true;
        MarketOrder exitOrder = OrderFactory.Market(
            Config.MarketKey,
            OrderSide.Sell,
            closeQty,
            reduceOnly: true,
            tags: [reasonTag]);
        SubmitOrder(exitOrder);
    }

    private decimal EstimateMarkToMarketEquity(decimal markPrice)
    {
        if (_instrument is null)
        {
            return 0m;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        if (account is null)
        {
            return 0m;
        }

        decimal quoteTotal = account.BalanceTotal(_instrument.QuoteCurrency)?.Amount ?? 0m;
        if (account.Type == AccountType.Cash)
        {
            decimal netBase = Portfolio.NetPosition(Config.MarketKey);
            return quoteTotal + (netBase * markPrice);
        }

        decimal unrealized = Portfolio.UnrealizedPnl(Config.MarketKey)?.Amount ?? 0m;
        return quoteTotal + unrealized;
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.OrderSide == OrderSide.Buy)
        {
            Order? entryOrder = Cache.Order(e.ClientOrderId);
            if (entryOrder is not { IsOpen: true })
            {
                _entryInFlight = false;
                _restingEntryId = null;
                PlaceProtectiveExitsAfterFill(e.LastPx.Value);
            }
        }
        else if (e.OrderSide == OrderSide.Sell)
        {
            if (_restingTpId is { } tpId && e.ClientOrderId == tpId)
            {
                MeanRevertExits++;
            }
            else if (_restingSlId is { } slId && e.ClientOrderId == slId)
            {
                StopLossExits++;
            }

            if (Portfolio.IsFlat(Config.MarketKey))
            {
                CancelWorkingExitOrders();
                _exitInFlight = false;
            }
        }
    }

    protected override void OnOrderDenied(OrderDenied e)
    {
        if (_restingEntryId == e.ClientOrderId)
        {
            _restingEntryId = null;
            _entryInFlight = false;
        }

        if (_restingTpId == e.ClientOrderId)
        {
            _restingTpId = null;
        }

        if (_restingSlId == e.ClientOrderId)
        {
            _restingSlId = null;
        }

        _exitInFlight = false;
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        if (_restingEntryId == e.ClientOrderId)
        {
            _restingEntryId = null;
            _entryInFlight = false;
        }

        if (_restingTpId == e.ClientOrderId)
        {
            _restingTpId = null;
        }

        if (_restingSlId == e.ClientOrderId)
        {
            _restingSlId = null;
        }

        _exitInFlight = false;
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        if (_restingEntryId == e.ClientOrderId)
        {
            _restingEntryId = null;
            _entryInFlight = false;
        }

        if (_restingTpId == e.ClientOrderId)
        {
            _restingTpId = null;
        }

        if (_restingSlId == e.ClientOrderId)
        {
            _restingSlId = null;
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        CancelWorkingExitOrders();
        _sizer.RecordClosedTrade(e.RealizedPnl.Amount);
        _entryStopPrice = 0m;
        _barsHeld = 0;
        _exitInFlight = false;
        _entryInFlight = false;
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

        Log.LogInformation("{Telemetry}", FormatTelemetrySummary());
    }

    protected override void OnReset()
    {
        base.OnReset();
        _vpin.Reset();
        _costGate.Reset();
        _sizer.Reset();
        _restingEntryId = null;
        _restingTpId = null;
        _restingSlId = null;
        _entryStopPrice = 0m;
        _restingEntryAge = 0;
        _barsHeld = 0;
        _exitInFlight = false;
        _entryInFlight = false;
        BarsProcessed = 0;
        EntrySignalsDetected = 0;
        VpinBlockedEntries = 0;
        VpinCanceledRestingBids = 0;
        StaleRestingBidsCanceled = 0;
        VpinEmergencyExits = 0;
        StopLossExits = 0;
        MeanRevertExits = 0;
        TimeStopExits = 0;
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        StrategySnapshot snapshot = new(
            BarsProcessed,
            EntrySignalsDetected,
            VpinBlockedEntries,
            VpinCanceledRestingBids,
            StaleRestingBidsCanceled,
            VpinEmergencyExits,
            StopLossExits,
            MeanRevertExits,
            TimeStopExits,
            _entryStopPrice,
            _barsHeld);

        byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(snapshot));
        return new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["snapshot"] = payload };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.TryGetValue("snapshot", out byte[]? payload) || payload.Length == 0)
        {
            return;
        }

        StrategySnapshot? snapshot = JsonSerializer.Deserialize<StrategySnapshot>(payload);
        if (snapshot is null)
        {
            return;
        }

        BarsProcessed = snapshot.BarsProcessed;
        EntrySignalsDetected = snapshot.EntrySignalsDetected;
        VpinBlockedEntries = snapshot.VpinBlockedEntries;
        VpinCanceledRestingBids = snapshot.VpinCanceledRestingBids;
        StaleRestingBidsCanceled = snapshot.StaleRestingBidsCanceled;
        VpinEmergencyExits = snapshot.VpinEmergencyExits;
        StopLossExits = snapshot.StopLossExits;
        MeanRevertExits = snapshot.MeanRevertExits;
        TimeStopExits = snapshot.TimeStopExits;
        _entryStopPrice = snapshot.EntryStopPrice;
        _barsHeld = snapshot.BarsHeld;
    }

    public string FormatTelemetrySummary() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"VpinKellyGuard[{StrategyId}] bars={BarsProcessed} signals={EntrySignalsDetected} vpinBlocked={VpinBlockedEntries} vpinCanceledBids={VpinCanceledRestingBids} staleBids={StaleRestingBidsCanceled} costBlocked={CostBlockedEntries} exits(tp={MeanRevertExits},sl={StopLossExits},vpinPanic={VpinEmergencyExits},time={TimeStopExits}) {_vpin.FormatStatus()} {_sizer.FormatStatus()}");

    private sealed record StrategySnapshot(
        long BarsProcessed,
        long EntrySignalsDetected,
        long VpinBlockedEntries,
        long VpinCanceledRestingBids,
        long StaleRestingBidsCanceled,
        long VpinEmergencyExits,
        long StopLossExits,
        long MeanRevertExits,
        long TimeStopExits,
        decimal EntryStopPrice,
        int BarsHeld);
}
