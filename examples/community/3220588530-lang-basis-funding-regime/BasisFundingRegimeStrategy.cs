using System.Globalization;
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

namespace Bytex.Community.BasisFundingRegime;

public enum EntryRegime
{
    None,
    TrendLong,
    TrendShort,
    CapitulationLong,
}

/// <summary>
/// Multi-asset USD-margined perpetual strategy that combines spot-perpetual basis, realized 8-hour funding rates,
/// true 24-hour volatility scaling, and multi-day trend structure with a progressive portfolio risk governor.
/// </summary>
public sealed class BasisFundingRegimeStrategy : Strategy<BasisFundingRegimeConfig>
{
    private readonly Venue _venue;
    private readonly Currency _settlementCurrency;
    private readonly PortfolioRiskGovernor _governor;
    private readonly Dictionary<MarketKey, AssetContext> _byPerp = new();
    private readonly Dictionary<CandleSeries, AssetContext> _byPerpSeries = new();
    private readonly Dictionary<CandleSeries, AssetContext> _bySpotSeries = new();

    public BasisFundingRegimeStrategy(BasisFundingRegimeConfig config)
        : base(ValidateConfig(config))
    {
        _venue = new Venue(config.Venue);
        _settlementCurrency = Currency.FromCode(config.SettlementCurrency);
        _governor = new PortfolioRiskGovernor(config);
    }

    private static BasisFundingRegimeConfig ValidateConfig(BasisFundingRegimeConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        return config;
    }

    protected override void OnStart()
    {
        _byPerp.Clear();
        _byPerpSeries.Clear();
        _bySpotSeries.Clear();
        _governor.Reset();

        foreach (AssetPairConfig pair in Config.Assets)
        {
            Instrument? perpInstrument = Cache.Instrument(pair.PerpMarketKey);
            Instrument? spotInstrument = Cache.Instrument(pair.SpotMarketKey);
            if (perpInstrument is null || spotInstrument is null)
            {
                Log.LogError(
                    "Missing instrument for pair {Perp}/{Spot} in cache; skipping subscription.",
                    pair.PerpMarketKey,
                    pair.SpotMarketKey);
                continue;
            }

            AssetContext ctx = new(pair, perpInstrument, new BasisFundingTracker(Config));
            _byPerp[pair.PerpMarketKey] = ctx;
            _byPerpSeries[pair.PerpCandleSeries] = ctx;
            _bySpotSeries[pair.SpotCandleSeries] = ctx;

            SubscribeBars(pair.SpotCandleSeries);
            SubscribeBars(pair.PerpCandleSeries);
            SubscribeFundingRates(pair.PerpMarketKey);
        }
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (_byPerp.TryGetValue(update.MarketKey, out AssetContext? ctx))
        {
            ctx.Tracker.OnFundingRate(update);
        }
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision)
        {
            return;
        }

        if (_bySpotSeries.TryGetValue(bar.CandleSeries, out AssetContext? spotCtx))
        {
            spotCtx.Tracker.OnSpotBar(bar);
            return;
        }

        if (!_byPerpSeries.TryGetValue(bar.CandleSeries, out AssetContext? ctx))
        {
            return;
        }

        AssetMarketSnapshot snap = ctx.Tracker.OnPerpBar(bar);
        decimal liveEquity = CurrentPortfolioEquity();
        _governor.UpdateEquity(bar.EventTime, liveEquity);

        if (!snap.IsReady)
        {
            return;
        }

        ctx.LastSnapshot = snap;

        if (!Portfolio.IsFlat(ctx.Pair.PerpMarketKey))
        {
            ManageOpenPosition(ctx, snap, bar);
            return;
        }

        if (ctx.PendingEntryOrderId is not null || HasWorkingOrders(ctx.Pair.PerpMarketKey))
        {
            return;
        }

        TryOpenPosition(ctx, snap, liveEquity);
    }

    private void TryOpenPosition(AssetContext ctx, AssetMarketSnapshot snap, decimal liveEquity)
    {
        int openCount = CountOpenPerpPositions();
        if (!_governor.CanOpenNewPosition(ctx.Pair.PerpMarketKey, snap.Timestamp, openCount))
        {
            return;
        }

        EntryRegime regime = EvaluateEntry(snap);
        if (regime == EntryRegime.None)
        {
            return;
        }

        OrderSide side = regime is EntryRegime.TrendLong or EntryRegime.CapitulationLong
            ? OrderSide.Buy
            : OrderSide.Sell;

        decimal stopDistance = snap.DailyAtr * Config.InitialStopDailyAtrMultiple;
        if (stopDistance <= 0m)
        {
            return;
        }

        decimal convictionScale = regime == EntryRegime.CapitulationLong
            ? Config.CapitulationRiskScale
            : ComputeTrendConvictionScale(regime, snap);

        decimal grossExposure = CurrentPortfolioGrossExposure();
        Quantity? qty = _governor.CalculateOrderQuantity(
            ctx.PerpInstrument,
            snap.PerpClose,
            stopDistance,
            liveEquity,
            grossExposure,
            convictionScale);

        if (qty is null)
        {
            return;
        }

        string tag = regime switch
        {
            EntryRegime.TrendLong => "TREND_LONG",
            EntryRegime.TrendShort => "TREND_SHORT",
            EntryRegime.CapitulationLong => "CAPITULATION_LONG",
            _ => "ENTRY",
        };

        MarketOrder entryOrder = OrderFactory.Market(ctx.Pair.PerpMarketKey, side, qty.Value, tags: [tag]);
        ctx.PendingEntryOrderId = entryOrder.ClientOrderId;
        ctx.PendingRegime = regime;
        ctx.PendingStopAtr = snap.DailyAtr;
        SubmitOrder(entryOrder);
    }

    public EntryRegime EvaluateEntry(AssetMarketSnapshot snap)
    {
        // Engine 1: Multi-day breakout trend following gated by realized 8h funding and spot-perp basis.
        bool bullishTrend = snap.FastEma > snap.SlowEma
            && snap.NormalizedTrend >= Config.MinNormalizedTrend
            && snap.PerpClose > snap.LongBreakoutUpper;
        bool longCarryAcceptable = !Config.EnableFundingBasisGates
            || (snap.FastFundingBps <= Config.MaxLongFundingBps && snap.BasisZScore <= Config.MaxLongBasisZScore);

        if (bullishTrend && longCarryAcceptable)
        {
            return EntryRegime.TrendLong;
        }

        // Carry-positive shorting: only short structural breakdowns while leveraged longs still pay funding carry.
        bool bearishTrend = snap.FastEma < snap.SlowEma
            && snap.NormalizedTrend <= -Config.MinNormalizedTrend
            && snap.PerpClose < snap.ShortBreakoutLower;
        bool shortCarryAcceptable = !Config.EnableFundingBasisGates
            || (snap.FastFundingBps >= Config.MinShortFundingBps && snap.BasisZScore >= Config.MinShortBasisZScore);

        if (bearishTrend && shortCarryAcceptable)
        {
            return EntryRegime.TrendShort;
        }

        // Engine 2: Carry-aligned capitulation rebound when shorts are crowded (negative funding + spot discount)
        // and price reclaims the 3-day EMA, collecting negative funding while riding forced short covering.
        if (!Config.EnableCapitulationLong || !Config.EnableFundingBasisGates)
        {
            return EntryRegime.None;
        }

        bool capitulationShortsReclaiming = snap.FundingZScore <= Config.CapitulationFundingZScore
            && snap.FastFundingBps <= Config.CapitulationFundingMaxBps
            && snap.SmoothedBasisBps <= Config.CapitulationBasisMaxBps
            && snap.PerpClose > snap.FastEma;

        if (capitulationShortsReclaiming)
        {
            return EntryRegime.CapitulationLong;
        }

        return EntryRegime.None;
    }

    private decimal ComputeTrendConvictionScale(EntryRegime regime, AssetMarketSnapshot snap)
    {
        if (!Config.EnableFundingBasisGates)
        {
            return 1.0m;
        }

        // Increase conviction when carry is favorable (trapped counterparty fuel), trim when carry is a headwind.
        if (regime == EntryRegime.TrendLong)
        {
            if (snap.FastFundingBps <= 0.75m)
            {
                return 1.20m;
            }

            if (snap.FastFundingBps >= 2.0m)
            {
                return 0.75m;
            }

            return 1.0m;
        }

        if (regime == EntryRegime.TrendShort)
        {
            return snap.FastFundingBps >= 1.25m ? 1.10m : 0.85m;
        }

        return 1.0m;
    }

    private void ManageOpenPosition(AssetContext ctx, AssetMarketSnapshot snap, Bar bar)
    {
        ctx.BarsInPosition++;
        bool isLong = Portfolio.IsNetLong(ctx.Pair.PerpMarketKey);

        if (isLong)
        {
            if (bar.High.Value > ctx.ExtremePrice)
            {
                ctx.ExtremePrice = bar.High.Value;
            }
        }
        else
        {
            if (ctx.ExtremePrice == 0m || bar.Low.Value < ctx.ExtremePrice)
            {
                ctx.ExtremePrice = bar.Low.Value;
            }
        }

        string? exitReason = EvaluateExitReason(ctx, snap, isLong);
        if (exitReason is not null)
        {
            ctx.ManualExitPending = true;
            CancelAllOrders(ctx.Pair.PerpMarketKey);
            CloseAllPositions(ctx.Pair.PerpMarketKey, tags: [exitReason]);
            return;
        }

        // Ratchet venue-side protective stop once favorable excursion clears TrailingActivationDailyAtrMultiple.
        decimal favorableMove = isLong
            ? ctx.ExtremePrice - ctx.EntryPrice
            : ctx.EntryPrice - ctx.ExtremePrice;

        if (favorableMove < snap.DailyAtr * Config.TrailingActivationDailyAtrMultiple)
        {
            return;
        }

        decimal candidateStop = isLong
            ? ctx.ExtremePrice - snap.DailyAtr * Config.TrailingStopDailyAtrMultiple
            : ctx.ExtremePrice + snap.DailyAtr * Config.TrailingStopDailyAtrMultiple;

        decimal tick = ctx.PerpInstrument.PriceIncrement.Value;
        if (isLong)
        {
            candidateStop = Math.Min(candidateStop, bar.Close.Value - tick);
            if (candidateStop <= ctx.CurrentStopPrice + snap.DailyAtr * Config.TrailingRatchetStepDailyAtr)
            {
                return;
            }
        }
        else
        {
            candidateStop = Math.Max(candidateStop, bar.Close.Value + tick);
            if (ctx.CurrentStopPrice > 0m && candidateStop >= ctx.CurrentStopPrice - snap.DailyAtr * Config.TrailingRatchetStepDailyAtr)
            {
                return;
            }
        }

        UpdateProtectiveStop(ctx, isLong, ctx.PerpInstrument.MakePrice(candidateStop));
    }

    private string? EvaluateExitReason(AssetContext ctx, AssetMarketSnapshot snap, bool isLong)
    {
        if (ctx.ActiveRegime == EntryRegime.CapitulationLong)
        {
            if (ctx.BarsInPosition >= Config.CapitulationMaxHoldBars && snap.PerpClose < snap.FastEma)
            {
                return "TIME_EXIT";
            }

            if (snap.FastFundingBps > 1.0m && snap.SmoothedBasisBps > 0m && snap.PerpClose < snap.ExitLower)
            {
                return "CARRY_NORMALIZED_EXIT";
            }

            return null;
        }

        if (isLong)
        {
            if (Config.EnableFundingBasisGates
                && snap.FastFundingBps >= Config.FundingExitPanicLongBps
                && snap.PerpClose < snap.FastEma)
            {
                return "FUNDING_PANIC_EXIT";
            }

            if (snap.PerpClose < snap.ExitLower)
            {
                return "CHANNEL_EXIT";
            }
        }
        else
        {
            if (Config.EnableFundingBasisGates
                && snap.FastFundingBps <= Config.FundingExitPanicShortBps
                && snap.PerpClose > snap.FastEma)
            {
                return "FUNDING_PANIC_EXIT";
            }

            if (snap.PerpClose > snap.ExitUpper)
            {
                return "CHANNEL_EXIT";
            }
        }

        return null;
    }

    private void UpdateProtectiveStop(AssetContext ctx, bool isLong, Price newTrigger)
    {
        if (ctx.ProtectiveStopOrderId is { } stopId && Cache.Order(stopId) is { IsClosed: false } existing)
        {
            if (!existing.IsPending)
            {
                ModifyOrder(existing, triggerPrice: newTrigger);
                ctx.CurrentStopPrice = newTrigger.Value;
            }

            return;
        }

        decimal netQty = Math.Abs(Portfolio.NetPosition(ctx.Pair.PerpMarketKey));
        if (netQty <= 0m)
        {
            return;
        }

        SubmitProtectiveStop(ctx, isLong, ctx.PerpInstrument.MakeQuantity(netQty), newTrigger);
    }

    private void SubmitProtectiveStop(AssetContext ctx, bool isLong, Quantity quantity, Price triggerPrice)
    {
        OrderSide stopSide = isLong ? OrderSide.Sell : OrderSide.Buy;
        StopMarketOrder stopOrder = OrderFactory.StopMarket(
            ctx.Pair.PerpMarketKey,
            stopSide,
            quantity,
            triggerPrice,
            reduceOnly: true,
            tags: ["PROTECTIVE_STOP"]);
        ctx.ProtectiveStopOrderId = stopOrder.ClientOrderId;
        ctx.CurrentStopPrice = triggerPrice.Value;
        SubmitOrder(stopOrder);
    }

    protected override void OnPositionOpened(PositionOpened e)
    {
        if (!_byPerp.TryGetValue(e.MarketKey, out AssetContext? ctx))
        {
            return;
        }

        bool isLong = e.EntrySide == PositionSide.Long;
        ctx.PendingEntryOrderId = null;
        ctx.ActiveRegime = ctx.PendingRegime != EntryRegime.None
            ? ctx.PendingRegime
            : (isLong ? EntryRegime.TrendLong : EntryRegime.TrendShort);
        ctx.PendingRegime = EntryRegime.None;
        ctx.EntryPrice = e.AvgPxOpen;
        ctx.ExtremePrice = e.AvgPxOpen;
        ctx.BarsInPosition = 0;
        ctx.ManualExitPending = false;

        decimal dailyAtr = ctx.PendingStopAtr > 0m ? ctx.PendingStopAtr : ctx.LastSnapshot.DailyAtr;
        if (dailyAtr <= 0m)
        {
            return;
        }

        decimal rawStop = isLong
            ? e.AvgPxOpen - dailyAtr * Config.InitialStopDailyAtrMultiple
            : e.AvgPxOpen + dailyAtr * Config.InitialStopDailyAtrMultiple;
        decimal tick = ctx.PerpInstrument.PriceIncrement.Value;
        decimal referenceClose = ctx.LastSnapshot.PerpClose > 0m ? ctx.LastSnapshot.PerpClose : e.AvgPxOpen;
        rawStop = isLong
            ? Math.Max(tick, Math.Min(rawStop, referenceClose - tick))
            : Math.Max(rawStop, referenceClose + tick);

        SubmitProtectiveStop(ctx, isLong, e.Quantity, ctx.PerpInstrument.MakePrice(rawStop));
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (!_byPerp.TryGetValue(e.MarketKey, out AssetContext? ctx))
        {
            return;
        }

        bool closedByStop = !ctx.ManualExitPending && e.RealizedPnl.Amount < 0m;
        if (closedByStop)
        {
            _governor.RecordStopOut(e.MarketKey, e.EventTime);
        }

        CancelAllOrders(e.MarketKey);
        ctx.ClearPositionState();
    }

    protected override void OnOrderDenied(OrderDenied e)
    {
        ClearPendingOnRejection(e.MarketKey, e.ClientOrderId, e.Reason);
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        ClearPendingOnRejection(e.MarketKey, e.ClientOrderId, e.Reason);
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        if (_byPerp.TryGetValue(e.MarketKey, out AssetContext? ctx) && ctx.ProtectiveStopOrderId == e.ClientOrderId)
        {
            ctx.ProtectiveStopOrderId = null;
        }
    }

    private void ClearPendingOnRejection(MarketKey marketKey, ClientOrderId orderId, string reason)
    {
        if (!_byPerp.TryGetValue(marketKey, out AssetContext? ctx))
        {
            return;
        }

        if (ctx.PendingEntryOrderId == orderId)
        {
            ctx.PendingEntryOrderId = null;
            ctx.PendingRegime = EntryRegime.None;
            Log.LogInformation("Entry order {OrderId} on {MarketKey} did not execute: {Reason}", orderId, marketKey, reason);
        }
        else if (ctx.ProtectiveStopOrderId == orderId)
        {
            ctx.ProtectiveStopOrderId = null;
            Log.LogWarning("Protective stop {OrderId} on {MarketKey} rejected/denied: {Reason}", orderId, marketKey, reason);
        }
    }

    protected override void OnReset()
    {
        base.OnReset();
        _governor.Reset();
        foreach (AssetContext ctx in _byPerp.Values)
        {
            ctx.ResetAll();
        }
    }

    protected override void OnStop()
    {
        foreach (MarketKey perpKey in _byPerp.Keys)
        {
            CancelAllOrders(perpKey);
        }
    }

    private decimal CurrentPortfolioEquity()
    {
        Account? account = Portfolio.Account(_venue);
        decimal total = account?.BalanceTotal(_settlementCurrency)?.Amount ?? Config.FallbackEquity;
        IReadOnlyDictionary<Currency, Money> unrealized = Portfolio.UnrealizedPnls(_venue);
        if (unrealized.TryGetValue(_settlementCurrency, out Money openPnl))
        {
            total += openPnl.Amount;
        }

        return total;
    }

    private decimal CurrentPortfolioGrossExposure()
    {
        decimal gross = 0m;
        foreach (MarketKey perpKey in _byPerp.Keys)
        {
            if (Portfolio.NetExposure(perpKey) is { } exposure)
            {
                gross += Math.Abs(exposure.Amount);
            }
        }

        return gross;
    }

    private int CountOpenPerpPositions()
    {
        int count = 0;
        foreach (MarketKey perpKey in _byPerp.Keys)
        {
            if (!Portfolio.IsFlat(perpKey))
            {
                count++;
            }
        }

        return count;
    }

    private bool HasWorkingOrders(MarketKey marketKey) =>
        Cache.OrdersOpen(marketKey: marketKey, strategyId: StrategyId).Count > 0
        || Cache.OrdersInflight(marketKey: marketKey, strategyId: StrategyId).Count > 0;

    public string DiagnosticsSummary() => string.Create(
        CultureInfo.InvariantCulture,
        $"Strategy={StrategyId} Assets={_byPerp.Count} {_governor.FormatStatus()}");

    private sealed class AssetContext
    {
        public AssetContext(AssetPairConfig pair, Instrument perpInstrument, BasisFundingTracker tracker)
        {
            Pair = pair;
            PerpInstrument = perpInstrument;
            Tracker = tracker;
        }

        public AssetPairConfig Pair { get; }

        public Instrument PerpInstrument { get; }

        public BasisFundingTracker Tracker { get; }

        public AssetMarketSnapshot LastSnapshot { get; set; }

        public ClientOrderId? PendingEntryOrderId { get; set; }

        public EntryRegime PendingRegime { get; set; }

        public decimal PendingStopAtr { get; set; }

        public EntryRegime ActiveRegime { get; set; }

        public decimal EntryPrice { get; set; }

        public decimal ExtremePrice { get; set; }

        public int BarsInPosition { get; set; }

        public ClientOrderId? ProtectiveStopOrderId { get; set; }

        public decimal CurrentStopPrice { get; set; }

        public bool ManualExitPending { get; set; }

        public void ClearPositionState()
        {
            PendingEntryOrderId = null;
            PendingRegime = EntryRegime.None;
            PendingStopAtr = 0m;
            ActiveRegime = EntryRegime.None;
            EntryPrice = 0m;
            ExtremePrice = 0m;
            BarsInPosition = 0;
            ProtectiveStopOrderId = null;
            CurrentStopPrice = 0m;
            ManualExitPending = false;
        }

        public void ResetAll()
        {
            Tracker.Reset();
            LastSnapshot = default;
            ClearPositionState();
        }
    }
}
