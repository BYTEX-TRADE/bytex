using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Lxp4.VolbandPullback;

/// <summary>
/// Makes <see cref="VolbandPullbackStrategy"/> discoverable when this assembly is loaded as a plugin
/// (<c>bytex --plugins &lt;dir&gt;</c>). The built-in <c>bytex.importable</c> provider resolves the strategy by
/// type name, so the plugin itself only has to register.
/// </summary>
public sealed class VolbandPullbackPlugin : IPlugin
{
    public string Id => "lxp4.volband-pullback";

    public string Version => typeof(VolbandPullbackPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}

/// <summary>One spot instrument the strategy trades, with the candle series it is evaluated on.</summary>
public sealed record VolbandInstrumentConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }
}

/// <summary>
/// Configuration of the strategy. Every member listed here is also a field of the strategy payload in
/// <c>backtest.json</c>; the payload is read strictly, so unknown members are refused rather than ignored.
/// </summary>
public sealed record VolbandPullbackConfig : StrategyConfig
{
    public required IReadOnlyList<VolbandInstrumentConfig> Instruments { get; init; }

    /// <summary>Simulated venue name the cash account lives on.</summary>
    public string Venue { get; init; } = "SIM";

    public string QuoteCurrency { get; init; } = "USDT";

    // ---- indicators / regime gate ----
    public int AtrPeriod { get; init; } = 14;

    public int LookbackBars { get; init; } = 20;

    public decimal GateLowerPct { get; init; } = 0.004m;

    public decimal GateUpperPct { get; init; } = 0.025m;

    // ---- breakout -> pullback state machine ----
    public int PullbackBars { get; init; } = 5;

    public decimal InvalidationAtrMult { get; init; } = 1.0m;

    // ---- exits ----
    public decimal TrailAtrMult { get; init; } = 3.0m;

    public int TimeStopBars { get; init; } = 24;

    public decimal MinMoveAtrMult { get; init; } = 1.0m;

    // ---- sizing / risk ----
    public decimal RiskPct { get; init; } = 0.01m;

    public decimal MaxPosPct { get; init; } = 0.50m;

    public int MaxConcurrentPositions { get; init; } = 2;

    public int LossStreakLimit { get; init; } = 3;

    public int CooldownTrades { get; init; } = 4;

    public decimal CooldownRiskMultiplier { get; init; } = 0.5m;

    /// <summary>
    /// Distance, as a fraction of the decision close, at which the next-open limit orders are placed through the market
    /// (buy above, sell below). They fill at the next candle's opening auction price, not at this collar; the collar only
    /// makes the limit non-binding in practice. A gap larger than the collar expires the order.
    /// </summary>
    public decimal AuctionCollarPct { get; init; } = 0.05m;

    // ---- cost filter ----
    public decimal FeeBpsPerSide { get; init; } = 10m;

    public decimal SlippageBpsPerSide { get; init; } = 2m;

    public decimal MaxRoundTripCostBps { get; init; } = 30m;
}

/// <summary>
/// Long-only spot strategy on hourly candles: a Donchian breakout inside an ATR% volatility band arms a signal,
/// the first pullback that touches the breakout level enters the next candle's open, and a chandelier-style ATR
/// trailing stop or a time stop exits. Order flow is a three-step state machine per instrument:
/// <c>Idle -&gt; Armed (breakout) -&gt; pullback touch within N candles -&gt; PendingEntry -&gt; InPosition -&gt; PendingExit</c>,
/// with <c>Armed -&gt; Idle</c> on timeout or invalidation.
/// </summary>
public sealed class VolbandPullbackStrategy : Strategy<VolbandPullbackConfig>
{
    private enum Phase
    {
        Idle,
        Armed,
        PendingEntry,
        InPosition,
        PendingExit,
    }

    private sealed class Leg
    {
        public required VolbandInstrumentConfig Config { get; init; }

        public required Instrument Instrument { get; init; }

        public required AverageTrueRange Atr { get; init; }

        public required DonchianChannel Donchian { get; init; }

        public Currency? BaseCurrency { get; init; }

        public Phase Phase { get; set; } = Phase.Idle;

        public decimal LastClose { get; set; }

        // Armed state
        public decimal BreakoutLevel { get; set; }

        public int BarsSinceBreakout { get; set; }

        // Pending entry
        public decimal DecisionAtr { get; set; }

        public ClientOrderId? EntryOrderId { get; set; }

        // Position
        public decimal EntryQty { get; set; }

        public decimal EntryNotional { get; set; }

        public decimal EntryCost { get; set; }

        public decimal EntryAtr { get; set; }

        public decimal HighestClose { get; set; }

        public int BarsHeld { get; set; }

        // Pending exit
        public ClientOrderId? ExitOrderId { get; set; }

        public decimal ExitProceeds { get; set; }

        public string? ExitReason { get; set; }

        public decimal EntryPrice => EntryQty > 0m ? EntryNotional / EntryQty : 0m;
    }

    private readonly List<Leg> _legs = new();
    private readonly Dictionary<CandleSeries, Leg> _bySeries = new();
    private readonly Dictionary<MarketKey, Leg> _byMarket = new();

    private int _lossStreak;
    private int _cooldownRemaining;
    private int _closedTrades;
    private int _wins;
    private int _losses;

    public VolbandPullbackStrategy(VolbandPullbackConfig config)
        : base(config)
    {
    }

    protected override void OnStart()
    {
        if (Config.Instruments.Count == 0)
        {
            Log.LogError("No instruments configured; the strategy will not trade.");
            return;
        }

        foreach (VolbandInstrumentConfig item in Config.Instruments)
        {
            Instrument? instrument = Cache.Instrument(item.MarketKey);
            if (instrument is null)
            {
                Log.LogError("Instrument {MarketKey} not found in the catalog; the strategy will not trade.", item.MarketKey);
                return;
            }

            Leg leg = new()
            {
                Config = item,
                Instrument = instrument,
                Atr = new AverageTrueRange(Config.AtrPeriod),
                Donchian = new DonchianChannel(Config.LookbackBars, excludeCurrent: true),
                BaseCurrency = instrument.BaseCurrency,
            };
            _legs.Add(leg);
            _bySeries[item.CandleSeries] = leg;
            _byMarket[item.MarketKey] = leg;

            // Indicators are updated with each bar before OnBar runs, so their values describe the bar just closed.
            RegisterIndicatorForBars(item.CandleSeries, leg.Atr);
            RegisterIndicatorForBars(item.CandleSeries, leg.Donchian);
            SubscribeBars(item.CandleSeries);
        }

        Log.LogInformation(
            "volband-pullback started: {Legs} leg(s), ATR{ATR}, Donchian {Lookback} excl. current, gate [{Lower:P2}, {Upper:P2}], "
            + "pullback window {Pullback} bars, invalidation {Invalidation}xATR, trail {Trail}xATR, time stop {TimeStop} bars / {MinMove}xATR, "
            + "risk {Risk:P2}, max position {MaxPos:P0}, max concurrent {MaxConcurrent}, loss streak {LossStreak} -> risk x{CooldownMult} for {CooldownTrades} trades, "
            + "next-open auction collar {Collar:P1}, round-trip cost filter {RoundTrip} bps <= {MaxCost} bps",
            _legs.Count, Config.AtrPeriod, Config.LookbackBars, Config.GateLowerPct, Config.GateUpperPct,
            Config.PullbackBars, Config.InvalidationAtrMult, Config.TrailAtrMult, Config.TimeStopBars, Config.MinMoveAtrMult,
            Config.RiskPct, Config.MaxPosPct, Config.MaxConcurrentPositions, Config.LossStreakLimit, Config.CooldownRiskMultiplier,
            Config.CooldownTrades, Config.AuctionCollarPct, RoundTripCostBps(), Config.MaxRoundTripCostBps);
    }

    protected override void OnBar(Bar bar)
    {
        if (!_bySeries.TryGetValue(bar.CandleSeries, out Leg? leg))
        {
            return;
        }

        decimal close = bar.Close.Value;
        leg.LastClose = close;
        if (!leg.Atr.IsInitialized || !leg.Donchian.IsInitialized)
        {
            return;
        }

        decimal atr = leg.Atr.Value;
        decimal low = bar.Low.Value;
        bool gateActive = InRegimeGate(atr, close);

        switch (leg.Phase)
        {
            case Phase.Armed:
                AdvanceArmed(leg, low, close, atr, gateActive);
                break;

            case Phase.InPosition:
                AdvancePosition(leg, close, atr);
                break;

            case Phase.Idle:
            case Phase.PendingEntry:
            case Phase.PendingExit:
            default:
                break;
        }

        // A fresh breakout is only considered while flat and uncommitted. If an armed signal expired on this bar
        // and the bar itself closes above the Donchian upper band, it arms a new signal here.
        if (leg.Phase == Phase.Idle && gateActive && close > leg.Donchian.Upper)
        {
            leg.BreakoutLevel = leg.Donchian.Upper;
            leg.BarsSinceBreakout = 0;
            leg.Phase = Phase.Armed;
            Log.LogInformation("{Time} {Market} ARM breakoutLevel={Level} close={Close} atr%={AtrPct:P3}",
                bar.EventTime, leg.Config.MarketKey, leg.BreakoutLevel, close, atr / close);
        }
    }

    private void AdvanceArmed(Leg leg, decimal low, decimal close, decimal atr, bool gateActive)
    {
        leg.BarsSinceBreakout++;
        decimal invalidationFloor = leg.BreakoutLevel - (Config.InvalidationAtrMult * atr);

        if (close < invalidationFloor)
        {
            // The breakout failed: the candle closed more than InvalidationAtrMult x ATR below the breakout level.
            Log.LogInformation("{Market} CANCEL invalidated close={Close} < floor={Floor}", leg.Config.MarketKey, close, invalidationFloor);
            leg.Phase = Phase.Idle;
            return;
        }

        if (low <= leg.BreakoutLevel)
        {
            // First pullback that touches the breakout level on the closed candle: enter at the next candle's open.
            if (gateActive)
            {
                TryEnter(leg, close, atr);
            }
            else
            {
                Log.LogInformation("{Market} CANCEL touch outside regime gate close={Close} atr%={AtrPct:P3}", leg.Config.MarketKey, close, atr / close);
                leg.Phase = Phase.Idle;
            }

            return;
        }

        if (leg.BarsSinceBreakout >= Config.PullbackBars)
        {
            Log.LogInformation("{Market} CANCEL timeout after {Bars} bars without a touch", leg.Config.MarketKey, leg.BarsSinceBreakout);
            leg.Phase = Phase.Idle;
        }
    }

    private void AdvancePosition(Leg leg, decimal close, decimal atr)
    {
        leg.BarsHeld++;
        if (close > leg.HighestClose)
        {
            leg.HighestClose = close;
        }

        decimal trailStop = leg.HighestClose - (Config.TrailAtrMult * atr);
        bool trailHit = close <= trailStop;
        bool timeStopHit = !trailHit
            && leg.BarsHeld >= Config.TimeStopBars
            && (leg.HighestClose - leg.EntryPrice) < (Config.MinMoveAtrMult * leg.EntryAtr);

        if (trailHit || timeStopHit)
        {
            SubmitExit(leg, trailHit ? "trail" : "time");
        }
    }

    private void TryEnter(Leg leg, decimal close, decimal atr)
    {
        leg.Phase = Phase.Idle;
        if (CountActiveSlots() >= Config.MaxConcurrentPositions)
        {
            Log.LogInformation("{Market} SKIP touch: max concurrent positions {Max} reached", leg.Config.MarketKey, Config.MaxConcurrentPositions);
            return;
        }

        if (RoundTripCostBps() > Config.MaxRoundTripCostBps)
        {
            Log.LogInformation("{Market} SKIP touch: round-trip cost {Cost} bps > cap {Cap} bps", leg.Config.MarketKey, RoundTripCostBps(), Config.MaxRoundTripCostBps);
            return;
        }

        decimal equity = Equity();
        decimal stopDistance = Config.TrailAtrMult * atr;
        if (equity <= 0m || stopDistance <= 0m || close <= 0m)
        {
            return;
        }

        decimal riskMultiplier = _cooldownRemaining > 0 ? Config.CooldownRiskMultiplier : 1m;
        decimal riskAmount = equity * Config.RiskPct * riskMultiplier;
        decimal riskQuantity = riskAmount / stopDistance;
        decimal capQuantity = equity * Config.MaxPosPct / close;
        decimal feeRate = Config.FeeBpsPerSide / 10_000m;
        decimal freeQuote = FreeQuote();
        // A buy limit at the auction collar reserves collarPrice x quantity x (1 + fee) of quote currency while it rests,
        // so affordability is computed against the collar price, not the close, to avoid an INSUFFICIENT_BALANCE denial.
        decimal affordable = freeQuote * 0.999m / (close * (1m + Config.AuctionCollarPct) * (1m + feeRate));
        decimal quantity = leg.Instrument.MakeQuantity(Math.Min(riskQuantity, Math.Min(capQuantity, affordable))).Value;
        if (quantity <= 0m || (leg.Instrument.MinQuantity is { } min && quantity < min.Value))
        {
            Log.LogInformation("{Market} SKIP touch: computed quantity {Qty} below the instrument minimum", leg.Config.MarketKey, quantity);
            return;
        }

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
        }

        leg.DecisionAtr = atr;
        leg.EntryQty = 0m;
        leg.EntryNotional = 0m;
        leg.EntryCost = 0m;
        leg.ExitProceeds = 0m;
        leg.ExitReason = null;
        leg.ExitOrderId = null;
        leg.Phase = Phase.PendingEntry;

        // TimeInForce.AtTheOpen rests the order until the next candle opens and fills it at that opening price. The price
        // is a collar AuctionCollarPct through the market so the opening auction fill is never blocked.
        Price collar = leg.Instrument.MakePrice(close * (1m + Config.AuctionCollarPct));
        Order order = OrderFactory.Limit(
            leg.Config.MarketKey, OrderSide.Buy, leg.Instrument.MakeQuantity(quantity), collar, TimeInForce.AtTheOpen, reduceOnly: false, tags: ["entry"]);
        leg.EntryOrderId = order.ClientOrderId;
        Log.LogInformation(
            "{Market} ENTER signal: qty={Qty} refClose={Close} equity={Equity:F2} riskMult={RiskMult} riskQty={RiskQty:F6} capQty={CapQty:F6}",
            leg.Config.MarketKey, quantity, close, equity, riskMultiplier, riskQuantity, capQuantity);
        SubmitOrder(order);
    }

    private void SubmitExit(Leg leg, string reason)
    {
        Position? position = Cache.PositionsOpen(marketKey: leg.Config.MarketKey, strategyId: StrategyId).FirstOrDefault();
        if (position is null || position.Quantity.Value <= 0m)
        {
            leg.Phase = Phase.Idle;
            return;
        }

        leg.ExitProceeds = 0m;
        leg.ExitReason = reason;
        leg.Phase = Phase.PendingExit;
        Price collar = leg.Instrument.MakePrice(leg.LastClose * (1m - Config.AuctionCollarPct));
        Order order = OrderFactory.Limit(
            leg.Config.MarketKey, OrderSide.Sell, position.Quantity, collar, TimeInForce.AtTheOpen, reduceOnly: true, tags: ["exit", reason]);
        leg.ExitOrderId = order.ClientOrderId;
        Log.LogInformation("{Market} EXIT signal ({Reason}): qty={Qty} highestClose={Highest:F4} lastClose={Close:F4}",
            leg.Config.MarketKey, reason, position.Quantity.Value, leg.HighestClose, leg.LastClose);
        SubmitOrder(order, position.Id);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (!_byMarket.TryGetValue(e.MarketKey, out Leg? leg))
        {
            return;
        }

        if (e.IsBuy && leg.EntryOrderId is { } entryId && e.ClientOrderId == entryId)
        {
            decimal qty = e.LastQty.Value;
            decimal px = e.LastPx.Value;
            leg.EntryQty += qty;
            leg.EntryNotional += qty * px;
            leg.EntryCost += (qty * px) + CommissionInQuote(e, leg);
            if (leg.Phase == Phase.PendingEntry)
            {
                leg.EntryAtr = leg.DecisionAtr;
                leg.HighestClose = px;
                leg.BarsHeld = 0;
                leg.Phase = Phase.InPosition;
            }

            Log.LogInformation("{Market} FILL entry qty={Qty} px={Px} fee={Fee} state={State}", e.MarketKey, qty, px, CommissionInQuote(e, leg), Portfolio.IsFlat(e.MarketKey) ? "flat" : "long");
        }
        else if (e.IsSell && leg.ExitOrderId is { } exitId && e.ClientOrderId == exitId)
        {
            decimal qty = e.LastQty.Value;
            decimal px = e.LastPx.Value;
            leg.ExitProceeds += (qty * px) - CommissionInQuote(e, leg);
            Log.LogInformation("{Market} FILL exit ({Reason}) qty={Qty} px={Px} fee={Fee}", e.MarketKey, leg.ExitReason, qty, px, CommissionInQuote(e, leg));
            if (Portfolio.IsFlat(e.MarketKey))
            {
                FinishTrade(leg);
            }
        }
    }

    protected override void OnOrderRejected(OrderRejected e) => ResetAfterUnfilledOrder(e.MarketKey, e.ClientOrderId, "rejected");

    protected override void OnOrderDenied(OrderDenied e) => ResetAfterUnfilledOrder(e.MarketKey, e.ClientOrderId, "denied");

    protected override void OnOrderCanceled(OrderCanceled e) => ResetAfterUnfilledOrder(e.MarketKey, e.ClientOrderId, "canceled");

    protected override void OnOrderExpired(OrderExpired e) => ResetAfterUnfilledOrder(e.MarketKey, e.ClientOrderId, "expired");

    private void ResetAfterUnfilledOrder(MarketKey marketKey, ClientOrderId orderId, string why)
    {
        if (!_byMarket.TryGetValue(marketKey, out Leg? leg))
        {
            return;
        }

        if (leg.Phase == Phase.PendingEntry && leg.EntryOrderId is { } entryId && orderId == entryId)
        {
            leg.EntryOrderId = null;
            leg.Phase = Phase.Idle;
            Log.LogWarning("{Market} entry order {Order} {Why}; returning to Idle", marketKey, orderId, why);
        }
        else if (leg.Phase == Phase.PendingExit && leg.ExitOrderId is { } exitId && orderId == exitId)
        {
            leg.ExitOrderId = null;
            leg.Phase = Phase.InPosition;
            Log.LogWarning("{Market} exit order {Order} {Why}; still long, will evaluate the exit again on the next close", marketKey, orderId, why);
        }
    }

    private void FinishTrade(Leg leg)
    {
        decimal pnl = leg.ExitProceeds - leg.EntryCost;
        _closedTrades++;
        if (pnl < 0m)
        {
            _losses++;
            _lossStreak++;
            if (_lossStreak >= Config.LossStreakLimit)
            {
                _cooldownRemaining = Config.CooldownTrades;
                _lossStreak = 0;
                Log.LogInformation("{Market} kill switch: {Limit} consecutive losses -> risk x{Mult} for the next {Trades} trades",
                    leg.Config.MarketKey, Config.LossStreakLimit, Config.CooldownRiskMultiplier, Config.CooldownTrades);
            }
        }
        else
        {
            _wins++;
            _lossStreak = 0;
        }

        Log.LogInformation(
            "{Market} TRADE closed #{Count} pnl={Pnl:F2} {Quote} entry={Entry:F2} exit={Exit:F2} qty={Qty} cooldownLeft={Cooldown}",
            leg.Config.MarketKey, _closedTrades, pnl, Config.QuoteCurrency, leg.EntryPrice, leg.ExitProceeds / Math.Max(leg.EntryQty, 1e-18m), leg.EntryQty, _cooldownRemaining);

        leg.EntryOrderId = null;
        leg.ExitOrderId = null;
        leg.EntryQty = 0m;
        leg.EntryNotional = 0m;
        leg.EntryCost = 0m;
        leg.ExitProceeds = 0m;
        leg.ExitReason = null;
        leg.HighestClose = 0m;
        leg.BarsHeld = 0;
        leg.Phase = Phase.Idle;
    }

    private bool InRegimeGate(decimal atr, decimal close)
    {
        if (close <= 0m)
        {
            return false;
        }

        decimal atrPct = atr / close;
        return atrPct >= Config.GateLowerPct && atrPct <= Config.GateUpperPct;
    }

    private decimal RoundTripCostBps() => 2m * (Config.FeeBpsPerSide + Config.SlippageBpsPerSide);

    private decimal CommissionInQuote(OrderFilled e, Leg leg) =>
        string.Equals(e.Commission.Currency.Code, Config.QuoteCurrency, StringComparison.Ordinal) ? e.Commission.Amount : 0m;

    private int CountActiveSlots() =>
        _legs.Count(l => l.Phase is Phase.PendingEntry or Phase.InPosition or Phase.PendingExit);

    private Account? Account()
    {
        return Portfolio.Account(new Venue(Config.Venue));
    }

    private decimal FreeQuote()
    {
        Account? account = Account();
        return account?.Balance(Currency.FromCode(Config.QuoteCurrency))?.Free.Amount ?? 0m;
    }

    private decimal Equity()
    {
        Account? account = Account();
        if (account is null)
        {
            return 0m;
        }

        decimal equity = account.Balance(Currency.FromCode(Config.QuoteCurrency))?.Total.Amount ?? 0m;
        foreach (Leg leg in _legs)
        {
            if (leg.BaseCurrency is { } baseCurrency && leg.LastClose > 0m)
            {
                equity += (account.Balance(baseCurrency)?.Total.Amount ?? 0m) * leg.LastClose;
            }
        }

        return equity;
    }

    protected override void OnStop()
    {
        foreach (Leg leg in _legs)
        {
            CancelAllOrders(leg.Config.MarketKey);
            CloseAllPositions(leg.Config.MarketKey);
        }

        Log.LogInformation("volband-pullback stopped: closed trades={Closed} wins={Wins} losses={Losses}", _closedTrades, _wins, _losses);
    }
}
