using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;

namespace Bytex.Community.CompressionBreakout;

/// <summary>Configuration for <see cref="CompressionBreakout"/>.</summary>
public sealed record CompressionBreakoutConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Prior bars forming the Donchian range that must be compressed and then broken.</summary>
    public int RangePeriod { get; init; } = 20;

    /// <summary>Trend filter period. Entries only while the close is above this EMA.</summary>
    public int TrendPeriod { get; init; } = 50;

    public int RsiPeriod { get; init; } = 14;

    public int AtrPeriod { get; init; } = 14;

    /// <summary>Maximum (range high - range low) / range middle for the prior range to count as compressed.</summary>
    public decimal MaxCompressionRatio { get; init; } = 0.015m;

    /// <summary>RSI must be at or above this value: momentum has turned up, not merely stopped falling.</summary>
    public decimal MinRsi { get; init; } = 50m;

    /// <summary>RSI must be at or below this value: the move is not already exhausted.</summary>
    public decimal MaxRsi { get; init; } = 75m;

    /// <summary>Maximum ATR / close at entry. Above it the bar is violent rather than compressed.</summary>
    public decimal MaxAtrRatio { get; init; } = 0.02m;

    /// <summary>Close-based stop distance, in multiples of the ATR recorded at entry.</summary>
    public decimal StopAtrMultiple { get; init; } = 1.5m;

    /// <summary>Close-based target distance, in multiples of the ATR recorded at entry (2R at the defaults).</summary>
    public decimal TargetAtrMultiple { get; init; } = 3.0m;

    /// <summary>Bars after entry at which an unresolved trade is closed regardless of price.</summary>
    public int MaxBarsHeld { get; init; } = 48;

    /// <summary>Bars with no new entry after an exit, to avoid paying fees to re-enter the same noise.</summary>
    public int CooldownBars { get; init; } = 12;

    /// <summary>Fixed quantity per trade, in base-currency units. Long only; no leverage is requested.</summary>
    public decimal TradeSize { get; init; } = 0.1m;
}

/// <summary>
/// Long-only volatility-compression breakout.
///
/// The idea is to trade the exit from a quiet range, not the range itself and
/// not a trend that is already extended: the prior <c>RangePeriod</c> bars must
/// form a narrow Donchian range, the close must break above that range (the
/// current bar is excluded from the range, so the breakout is measurable), the
/// close must sit above a slower EMA, and RSI must confirm momentum without
/// being exhausted. Risk is defined at entry from ATR: a close 1.5 ATR below
/// the entry close stops the trade, a close 3 ATR above takes the target, a
/// close back below the trend EMA invalidates the premise, and a time stop
/// closes a trade that goes nowhere. A cooldown after every exit keeps the
/// strategy from re-entering the same chop and donating the edge to fees.
///
/// All decisions are made on bar closes with market orders. The entry
/// reference price is the signal bar's close, not the eventual fill price, so
/// stop and target distances are approximate by the amount of any slippage.
/// </summary>
public sealed class CompressionBreakout : Strategy<CompressionBreakoutConfig>
{
    private readonly DonchianChannel _range;
    private readonly ExponentialMovingAverage _trend;
    private readonly RelativeStrengthIndex _rsi;
    private readonly AverageTrueRange _atr;

    private Instrument? _instrument;
    private bool _positionOpen;
    private decimal _entryClose;
    private decimal _entryAtr;
    private int _barsHeld;
    private int _cooldownRemaining;

    public CompressionBreakout(CompressionBreakoutConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.RangePeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.TrendPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.RsiPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.AtrPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MaxCompressionRatio, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MaxAtrRatio, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.StopAtrMultiple, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.TargetAtrMultiple, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MaxBarsHeld, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.CooldownBars, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.TradeSize, 0m);
        if (config.MinRsi < 0m || config.MaxRsi > 100m || config.MinRsi >= config.MaxRsi)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "RSI bounds must satisfy 0 <= MinRsi < MaxRsi <= 100.");
        }

        // excludeCurrent: the range is the bars before this one, so a close
        // above its upper band is a breakout rather than a tautology.
        _range = new DonchianChannel(config.RangePeriod, excludeCurrent: true);
        _trend = new ExponentialMovingAverage(config.TrendPeriod);
        _rsi = new RelativeStrengthIndex(config.RsiPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Stop();
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _range);
        RegisterIndicatorForBars(Config.CandleSeries, _trend);
        RegisterIndicatorForBars(Config.CandleSeries, _rsi);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null
            || !_range.IsInitialized
            || !_trend.IsInitialized
            || !_rsi.IsInitialized
            || !_atr.IsInitialized)
        {
            return;
        }

        decimal close = bar.Close.Value;

        if (_positionOpen)
        {
            _barsHeld++;
            bool stopped = close <= _entryClose - (Config.StopAtrMultiple * _entryAtr);
            bool target = close >= _entryClose + (Config.TargetAtrMultiple * _entryAtr);
            bool invalidated = close < _trend.Value;
            bool timedOut = _barsHeld >= Config.MaxBarsHeld;
            if (stopped || target || invalidated || timedOut)
            {
                CloseAllPositions(Config.MarketKey);
                _positionOpen = false;
                _barsHeld = 0;
                _cooldownRemaining = Config.CooldownBars;
            }

            return;
        }

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
            return;
        }

        if (!Portfolio.IsFlat(Config.MarketKey) || close <= 0m || _range.Middle <= 0m || _atr.Value <= 0m)
        {
            return;
        }

        decimal compressionRatio = (_range.Upper - _range.Lower) / _range.Middle;
        decimal atrRatio = _atr.Value / close;

        bool compressed = compressionRatio <= Config.MaxCompressionRatio;
        bool breakout = close > _range.Upper;
        bool uptrend = close > _trend.Value;
        bool momentum = _rsi.Value >= Config.MinRsi && _rsi.Value <= Config.MaxRsi;
        bool calmEnough = atrRatio <= Config.MaxAtrRatio;

        if (compressed && breakout && uptrend && momentum && calmEnough)
        {
            SubmitOrder(OrderFactory.Market(
                Config.MarketKey,
                OrderSide.Buy,
                _instrument.MakeQuantity(Config.TradeSize)));
            _positionOpen = true;
            _entryClose = close;
            _entryAtr = _atr.Value;
            _barsHeld = 0;
        }
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
        _positionOpen = false;
    }
}
