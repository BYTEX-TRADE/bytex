using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace TunnelOrderFlow;

/// <summary>Configuration for <see cref="TunnelOrderFlowStrategy"/>.</summary>
public sealed record TunnelOrderFlowConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Tunnel EMA periods, fastest first. The defaults are the tunnel the author trades.</summary>
    public int[] TunnelPeriods { get; init; } = [144, 196, 576, 676];

    /// <summary>Footprint price-bucket size in quote currency.</summary>
    public decimal PriceBucket { get; init; } = 25m;

    /// <summary>Diagonal imbalance ratio that counts as one imbalance level.</summary>
    public decimal ImbalanceRatio { get; init; } = 3m;

    /// <summary>Consecutive imbalance levels that count as stacked.</summary>
    public int StackedLevels { get; init; } = 3;

    /// <summary>Minimum aggressive-buy share of bar volume on the confirmation bar.</summary>
    public decimal MinBuyShare { get; init; } = 0.55m;

    /// <summary>Fixed notional per trade in quote currency.</summary>
    public decimal TradeNotional { get; init; } = 25000m;

    /// <summary>
    /// Stop distance in ATR(14) multiples. 2 ATR, not 1.5: a pullback to the
    /// fast tunnel line is routinely retested once before it continues, and a
    /// 1.5 ATR stop sits inside that retest noise.
    /// </summary>
    public decimal StopAtrMultiple { get; init; } = 2.0m;

    /// <summary>
    /// Target distance as a multiple of the stop distance (R). 2.5R: this is
    /// a trend-continuation entry, so capping winners at 2R truncates the
    /// moves the tunnel filter exists to catch, and with 0.1% fees each way
    /// the round trip costs 0.2% of notional before price moves at all.
    /// </summary>
    public decimal TargetRMultiple { get; init; } = 2.5m;

    /// <summary>Bars after which an open position is closed regardless (96 x 15m = 24h).</summary>
    public int TimeStopBars { get; init; } = 96;

    /// <summary>Bars to wait after an exit before the next entry.</summary>
    public int CooldownBars { get; init; } = 16;
}

/// <summary>
/// Long-only order-flow confirmation at a tunnel pullback.
///
/// The idea, as the author trades it manually: location first, order flow only
/// confirms or vetoes. Location here is mechanical and deliberately narrow -
/// the EMA tunnel (144/196/576/676) fully stacked bullish with a rising fast
/// line, and price pulling back to touch the fast tunnel line and closing back
/// above it. Fibonacci and harmonic levels are drawn by hand in the author's
/// own trading and are NOT approximated here; pretending an algorithm picks
/// the same swing points would be false precision.
///
/// At that location the trade still needs aggressive-flow confirmation from
/// the footprint of the closed bar: positive delta with buyers taking at
/// least <see cref="TunnelOrderFlowConfig.MinBuyShare"/> of volume, plus one
/// of stacked diagonal buy imbalance, prior-bar sell absorption, or CVD
/// divergence (price lower low, cumulative delta higher). Without it, no
/// trade - that veto is the point of the strategy.
///
/// Exits: 2xATR stop, 2.5R target, 24h time stop, or a flow exit (stacked
/// sell imbalance, negative delta, close back below the fast tunnel line).
/// Spot backtests cannot short, so the mirror-image short setup is used only
/// as an exit/veto here, not traded.
/// </summary>
public sealed class TunnelOrderFlowStrategy : Strategy<TunnelOrderFlowConfig>
{
    private readonly ExponentialMovingAverage[] _tunnel;
    private readonly AverageTrueRange _atr = new(14);
    private readonly List<BarFlow> _history = [];
    private readonly Dictionary<decimal, (decimal Buy, decimal Sell)> _footprint = [];
    private Instrument? _instrument;
    private decimal _cvd;
    private decimal _entryPrice;
    private decimal _stopPrice;
    private decimal _targetPrice;
    private int _barsHeld;
    private int _cooldown;
    private int _barIndex;

    public TunnelOrderFlowStrategy(TunnelOrderFlowConfig config)
        : base(config)
    {
        _tunnel = [.. config.TunnelPeriods.Select(p => new ExponentialMovingAverage(p))];
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found; stopping", Config.MarketKey);
            Stop();
            return;
        }

        foreach (ExponentialMovingAverage ema in _tunnel)
        {
            RegisterIndicatorForBars(Config.CandleSeries, ema);
        }

        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
        SubscribeTradeTicks(Config.MarketKey);
    }

    protected override void OnTradeTick(TradeTick tick)
    {
        if (tick.MarketKey != Config.MarketKey)
        {
            return;
        }

        decimal bucket = Math.Floor(tick.Price.Value / Config.PriceBucket) * Config.PriceBucket;
        (decimal buy, decimal sell) = _footprint.GetValueOrDefault(bucket);
        if (tick.Aggressor == AggressorSide.Buyer)
        {
            buy += tick.Size.Value;
            _cvd += tick.Size.Value;
        }
        else if (tick.Aggressor == AggressorSide.Seller)
        {
            sell += tick.Size.Value;
            _cvd -= tick.Size.Value;
        }

        _footprint[bucket] = (buy, sell);
    }

    protected override void OnBar(Bar bar)
    {
        _barIndex++;
        BarFlow flow = Summarize(bar);
        _history.Add(flow);
        _footprint.Clear();
        if (_cooldown > 0)
        {
            _cooldown--;
        }

        if (_instrument is null || !_tunnel.All(e => e.IsInitialized) || !_atr.IsInitialized)
        {
            return;
        }

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            ManagePosition(bar, flow);
            return;
        }

        if (_cooldown > 0 || _history.Count < 21)
        {
            return;
        }

        if (IsEntry(bar, flow))
        {
            decimal quantity = Config.TradeNotional / bar.Close.Value;
            _entryPrice = bar.Close.Value;
            _stopPrice = _entryPrice - (Config.StopAtrMultiple * _atr.Value);
            _targetPrice = _entryPrice + (Config.TargetRMultiple * Config.StopAtrMultiple * _atr.Value);
            _barsHeld = 0;
            SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(quantity)));
            Log.LogInformation(
                "Entry {Close} delta {Delta} stackedBuy {Stacked} absorption {Absorption} divergence {Divergence}",
                bar.Close.Value, flow.Delta, flow.StackedBuy, flow.AbsorptionBefore, flow.Divergence);
        }
    }

    private void ManagePosition(Bar bar, BarFlow flow)
    {
        _barsHeld++;
        string? reason = null;
        if (bar.Low.Value <= _stopPrice)
        {
            reason = "stop";
        }
        else if (bar.High.Value >= _targetPrice)
        {
            reason = "target";
        }
        else if (_barsHeld >= Config.TimeStopBars)
        {
            reason = "time";
        }
        else if (flow.StackedSell >= Config.StackedLevels && flow.Delta < 0m && bar.Close.Value < _tunnel[0].Value)
        {
            reason = "flow";
        }

        if (reason is not null)
        {
            CloseAllPositions(Config.MarketKey);
            _cooldown = Config.CooldownBars;
            Log.LogInformation("Exit ({Reason}) at bar close {Close}", reason, bar.Close.Value);
        }
    }

    private bool IsEntry(Bar bar, BarFlow flow)
    {
        // Location: tunnel fully stacked bullish, fast line rising, pullback
        // touching the fast line and closing back above it.
        bool stacked = _tunnel[0].Value > _tunnel[1].Value
            && _tunnel[1].Value > _tunnel[2].Value
            && _tunnel[2].Value > _tunnel[3].Value;
        bool rising = _history.Count > 8 && _tunnel[0].Value > _history[^9].FastEma;
        bool location = bar.Low.Value <= _tunnel[0].Value * 1.003m && bar.Close.Value > _tunnel[0].Value;
        if (!stacked || !rising || !location || bar.Close.Value <= _tunnel[2].Value)
        {
            return false;
        }

        // Confirmation: aggressive buyers in control of the bar, plus one
        // structural order-flow read. Anything less is a veto.
        decimal total = flow.BuyVolume + flow.SellVolume;
        if (total <= 0m || flow.Delta <= 0m || flow.BuyVolume / total < Config.MinBuyShare)
        {
            return false;
        }

        return flow.StackedBuy >= Config.StackedLevels || flow.AbsorptionBefore || flow.Divergence;
    }

    private BarFlow Summarize(Bar bar)
    {
        decimal buy = _footprint.Values.Sum(v => v.Buy);
        decimal sell = _footprint.Values.Sum(v => v.Sell);

        int Stacked(bool buySide)
        {
            int best = 0;
            int run = 0;
            foreach (decimal bucket in _footprint.Keys.Order())
            {
                (decimal b, decimal s) = _footprint[bucket];
                decimal numerator = buySide ? b : s;
                decimal diagonal = buySide
                    ? _footprint.GetValueOrDefault(bucket - Config.PriceBucket).Sell
                    : _footprint.GetValueOrDefault(bucket + Config.PriceBucket).Buy;
                if (numerator >= 0.5m && numerator >= Config.ImbalanceRatio * Math.Max(diagonal, 0.000001m))
                {
                    run++;
                    best = Math.Max(best, run);
                }
                else
                {
                    run = 0;
                }
            }

            return best;
        }

        bool absorptionBefore = false;
        bool divergence = false;
        if (_history.Count >= 20)
        {
            BarFlow prev = _history[^1];
            decimal prevTotal = prev.BuyVolume + prev.SellVolume;
            decimal medianVolume = _history.TakeLast(20).Select(h => h.Volume).Order().ElementAt(10);
            absorptionBefore = prevTotal > 0m
                && prev.SellVolume / prevTotal >= 0.60m
                && prev.Volume >= 1.2m * medianVolume
                && prev.Close >= prev.Low + (0.5m * (prev.High - prev.Low));

            BarFlow lowest = _history.TakeLast(20).MinBy(h => h.Low)!;
            divergence = bar.Low.Value < lowest.Low && _cvd > lowest.Cvd;
        }

        return new BarFlow(
            bar.Open.Value, bar.High.Value, bar.Low.Value, bar.Close.Value, bar.Volume.Value,
            buy, sell, buy - sell, _cvd, Stacked(true), Stacked(false),
            absorptionBefore, divergence, _tunnel[0].Value);
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }

    private sealed record BarFlow(
        decimal Open, decimal High, decimal Low, decimal Close, decimal Volume,
        decimal BuyVolume, decimal SellVolume, decimal Delta, decimal Cvd,
        int StackedBuy, int StackedSell, bool AbsorptionBefore, bool Divergence, decimal FastEma);
}
