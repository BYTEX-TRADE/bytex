using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.DonchianAtrRegime;

/// <summary>
/// Configuration for <see cref="DonchianAtrRegimeStrategy"/>.
/// </summary>
public sealed record DonchianAtrRegimeConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Lookback bars for the Donchian entry high channel (strictly prior bars).</summary>
    public int EntryLookback { get; init; } = 24;

    /// <summary>Lookback bars for the Donchian exit low channel (strictly prior bars).</summary>
    public int ExitLookback { get; init; } = 12;

    /// <summary>Fast EMA period for macro trend regime confirmation.</summary>
    public int FastEmaPeriod { get; init; } = 20;

    /// <summary>Slow EMA period for macro trend regime confirmation.</summary>
    public int SlowEmaPeriod { get; init; } = 60;

    /// <summary>Wilder ATR period for volatility regime gating and Chandelier stop.</summary>
    public int AtrPeriod { get; init; } = 14;

    /// <summary>Minimum ATR-to-close ratio required to avoid dead/choppy markets.</summary>
    public decimal MinAtrPct { get; init; } = 0.0004m;

    /// <summary>Maximum ATR-to-close ratio allowed to avoid blow-off volatility spikes.</summary>
    public decimal MaxAtrPct { get; init; } = 0.025m;

    /// <summary>ATR multiple below post-entry peak high for the Chandelier trailing stop.</summary>
    public decimal StopAtrMultiple { get; init; } = 2.5m;

    /// <summary>Reference quote equity used for volatility-normalized position sizing.</summary>
    public decimal ReferenceEquity { get; init; } = 1_000_000m;

    /// <summary>Fraction of reference equity risked per stop-loss distance (e.g. 0.01 = 1%).</summary>
    public decimal RiskFraction { get; init; } = 0.01m;

    /// <summary>Maximum fraction of reference equity allocated to a single position.</summary>
    public decimal MaxNotionalFraction { get; init; } = 0.25m;

    /// <summary>Minimum order quantity in base currency.</summary>
    public decimal MinTradeSize { get; init; } = 0.01m;

    /// <summary>Bars to wait after a losing exit before allowing another entry.</summary>
    public int CooldownBars { get; init; } = 8;

    /// <summary>Maximum number of bars a position may remain open before a time-based exit.</summary>
    public int MaxHoldBars { get; init; } = 180;
}

/// <summary>
/// Long-only C# community strategy combining a lookahead-free Donchian breakout,
/// EMA trend regime filter, ATR volatility band gate, volatility-normalized sizing,
/// Chandelier ATR trailing stop, time stop, and post-loss cooldown.
/// </summary>
public sealed class DonchianAtrRegimeStrategy : Strategy<DonchianAtrRegimeConfig>
{
    private readonly ExponentialMovingAverage _fastEma;
    private readonly ExponentialMovingAverage _slowEma;
    private readonly AverageTrueRange _atr;
    private readonly Queue<decimal> _entryHighs = new();
    private readonly Queue<decimal> _exitLows = new();

    private Instrument? _instrument;
    private decimal _entryPrice;
    private decimal _peakHigh;
    private int _barsInPosition;
    private int _cooldownRemaining;

    public DonchianAtrRegimeStrategy(DonchianAtrRegimeConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.EntryLookback, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.ExitLookback, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.FastEmaPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.SlowEmaPeriod, config.FastEmaPeriod);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.AtrPeriod, 2);

        _fastEma = new ExponentialMovingAverage(config.FastEmaPeriod);
        _slowEma = new ExponentialMovingAverage(config.SlowEmaPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found; stopping strategy", Config.MarketKey);
            Stop();
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _fastEma);
        RegisterIndicatorForBars(Config.CandleSeries, _slowEma);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        decimal close = bar.Close.Value;
        decimal high = bar.High.Value;
        decimal low = bar.Low.Value;

        bool channelsReady = _entryHighs.Count >= Config.EntryLookback && _exitLows.Count >= Config.ExitLookback;
        decimal priorDonchianHigh = channelsReady ? MaxOf(_entryHighs) : 0m;
        decimal priorDonchianLow = channelsReady ? MinOf(_exitLows) : 0m;

        // Advance rolling windows only after capturing prior-bar channel bounds (strictly lookahead-free).
        EnqueueBounded(_entryHighs, high, Config.EntryLookback);
        EnqueueBounded(_exitLows, low, Config.ExitLookback);

        if (!_fastEma.IsInitialized || !_slowEma.IsInitialized || !_atr.IsInitialized || !channelsReady || close <= 0m)
        {
            return;
        }

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
        }

        decimal atrValue = _atr.Value;

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            _barsInPosition++;
            if (high > _peakHigh)
            {
                _peakHigh = high;
            }

            decimal chandelierStop = _peakHigh - (Config.StopAtrMultiple * atrValue);
            decimal effectiveStop = Math.Max(chandelierStop, priorDonchianLow);
            bool hitStop = close <= effectiveStop;
            bool hitTimeStop = _barsInPosition >= Config.MaxHoldBars;

            if (hitStop || hitTimeStop)
            {
                if (_entryPrice > 0m && close < _entryPrice)
                {
                    _cooldownRemaining = Config.CooldownBars;
                }

                CloseAllPositions(Config.MarketKey);
                ResetPositionState();
            }

            return;
        }

        if (!Portfolio.IsFlat(Config.MarketKey) || _cooldownRemaining > 0)
        {
            return;
        }

        decimal atrPct = atrValue / close;
        bool trendBullish = _fastEma.Value > _slowEma.Value;
        bool volatilityInBand = atrPct >= Config.MinAtrPct && atrPct <= Config.MaxAtrPct;
        bool breakoutTriggered = close > priorDonchianHigh;

        if (trendBullish && volatilityInBand && breakoutTriggered)
        {
            decimal qtyValue = ComputePositionSize(close, atrValue, _instrument.SizePrecision);
            if (qtyValue >= Config.MinTradeSize)
            {
                _entryPrice = close;
                _peakHigh = high;
                _barsInPosition = 0;
                SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(qtyValue)));
            }
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.OrderSide == OrderSide.Buy)
        {
            _entryPrice = e.LastPx.Value;
            if (e.LastPx.Value > _peakHigh)
            {
                _peakHigh = e.LastPx.Value;
            }
        }

        string msg = string.Create(
            CultureInfo.InvariantCulture,
            $"Filled {e.OrderSide} {e.LastQty} @ {e.LastPx} ({e.LiquiditySide})");
        Log.LogInformation("{FillSummary}", msg);
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
        ResetPositionState();
    }

    private decimal ComputePositionSize(decimal close, decimal atrValue, byte sizePrecision)
    {
        decimal stopDistance = Config.StopAtrMultiple * atrValue;
        if (stopDistance <= 0m || close <= 0m)
        {
            return 0m;
        }

        decimal riskBudget = Config.ReferenceEquity * Config.RiskFraction;
        decimal riskSizedQty = riskBudget / stopDistance;
        decimal maxNotionalQty = (Config.ReferenceEquity * Config.MaxNotionalFraction) / close;
        decimal clampedQty = Math.Min(riskSizedQty, maxNotionalQty);
        return Math.Round(clampedQty, sizePrecision, MidpointRounding.ToZero);
    }

    private void ResetPositionState()
    {
        _entryPrice = 0m;
        _peakHigh = 0m;
        _barsInPosition = 0;
    }

    private static void EnqueueBounded(Queue<decimal> queue, decimal value, int limit)
    {
        queue.Enqueue(value);
        while (queue.Count > limit)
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

    private static decimal MinOf(Queue<decimal> values)
    {
        decimal min = decimal.MaxValue;
        foreach (decimal v in values)
        {
            if (v < min)
            {
                min = v;
            }
        }

        return min;
    }
}
