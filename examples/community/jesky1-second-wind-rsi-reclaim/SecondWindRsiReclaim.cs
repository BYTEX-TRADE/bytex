using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.SecondWind;

/// <summary>
/// Second-Wind RSI Reclaim — ride the uptrend's second wind, not its first headline.
///
/// Long only, BTC/USDT 1H. An established uptrend (EMA50 above EMA200) pulls back
/// until RSI(14) resets under 40; the entry is RSI reclaiming 40, i.e. momentum
/// turning back up while the trend filter is still on. Risk is defined by the
/// 24-bar range low minus 1 ATR, the target is 3R, the stop trails to breakeven
/// after +1R, and the position exits on RSI over 75 or after 168 bars.
/// Position size risks 1% of equity to the stop (capped at 95% notional).
///
/// Python mirror with identical rules: backtest.py in the submission repo.
/// Built and run against the official engine; see README.md.
/// </summary>
public sealed record SecondWindConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }
    public required CandleSeries CandleSeries { get; init; }
    public int EmaFastPeriod { get; init; } = 50;
    public int EmaSlowPeriod { get; init; } = 200;
    public decimal RsiEntry { get; init; } = 40m;
    public decimal RsiExit { get; init; } = 75m;
    public int RangeLookback { get; init; } = 24;
    public decimal AtrStopBuffer { get; init; } = 1.0m;
    public decimal TargetR { get; init; } = 3m;
    public decimal RiskPercent { get; init; } = 1m;
    public int TimeStopBars { get; init; } = 168;
    public decimal StartingEquity { get; init; } = 100_000m;
}

public sealed class SecondWindRsiReclaim : Strategy<SecondWindConfig>
{
    private readonly ExponentialMovingAverage _emaFast;
    private readonly ExponentialMovingAverage _emaSlow;
    private readonly RelativeStrengthIndex _rsi;
    private readonly AverageTrueRange _atr;
    private readonly Queue<decimal> _lows = new();
    private Instrument? _instrument;
    private decimal _prevRsi;
    private bool _hasPrevRsi;
    private decimal _entry, _stop, _target, _qty;
    private int _barsHeld;
    private bool _breakeven;

    public SecondWindRsiReclaim(SecondWindConfig config) : base(config)
    {
        _emaFast = new ExponentialMovingAverage(config.EmaFastPeriod);
        _emaSlow = new ExponentialMovingAverage(config.EmaSlowPeriod);
        _rsi = new RelativeStrengthIndex(14);
        _atr = new AverageTrueRange(14);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }
        RegisterIndicatorForBars(Config.CandleSeries, _emaFast);
        RegisterIndicatorForBars(Config.CandleSeries, _emaSlow);
        RegisterIndicatorForBars(Config.CandleSeries, _rsi);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || !_emaSlow.IsInitialized || !_rsi.IsInitialized || !_atr.IsInitialized)
            return;

        decimal close = bar.Close;
        bool inPosition = Portfolio.IsNetLong(Config.MarketKey);

        if (inPosition)
        {
            _barsHeld++;
            if (!_breakeven && close >= _entry + (_target - _entry) / Config.TargetR)
            {
                _stop = _entry;
                _breakeven = true;
            }
            bool exit = bar.Low <= _stop || bar.High >= _target
                        || _rsi.Value > Config.RsiExit || _barsHeld >= Config.TimeStopBars;
            if (exit)
            {
                CloseAllPositions(Config.MarketKey);
                _barsHeld = 0;
                _breakeven = false;
            }
        }
        else if (_hasPrevRsi && _lows.Count >= Config.RangeLookback
                 && _emaFast.Value > _emaSlow.Value
                 && _rsi.Value > Config.RsiEntry && _prevRsi <= Config.RsiEntry)
        {
            _entry = close;
            _stop = _lows.Min() - Config.AtrStopBuffer * _atr.Value;
            if (_entry > _stop)
            {
                decimal riskCash = Config.StartingEquity * Config.RiskPercent / 100m;
                _qty = Math.Min(riskCash / (_entry - _stop), Config.StartingEquity * 0.95m / _entry);
                _target = _entry + Config.TargetR * (_entry - _stop);
                _barsHeld = 0;
                _breakeven = false;
                SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy,
                    _instrument.MakeQuantity(_qty)));
            }
        }

        _lows.Enqueue(bar.Low);
        while (_lows.Count > Config.RangeLookback) _lows.Dequeue();
        _prevRsi = _rsi.Value;
        _hasPrevRsi = true;
    }

    protected override void OnOrderFilled(OrderFilled e) =>
        Log.LogInformation("Filled {Side} {Qty} @ {Px} ({Liquidity})", e.OrderSide, e.LastQty, e.LastPx, e.LiquiditySide);

    protected override void OnStop()
    {
        if (_instrument is null) return;
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }
}
