using System;
using System.Collections.Generic;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Community.DonchianVolBreakout;

/// <summary>
/// Configuration parameters for <see cref="DonchianVolBreakout"/>.
/// </summary>
public sealed record DonchianVolBreakoutConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>
    /// Lookback length (in prior bars, excluding the current bar) for the long breakout high.
    /// </summary>
    public int DonchianPeriod { get; init; } = 100;

    /// <summary>
    /// Lookback length (in prior bars, excluding the current bar) for the channel exit low.
    /// Must be strictly less than <see cref="DonchianPeriod"/>.
    /// </summary>
    public int ExitPeriod { get; init; } = 50;

    public int AtrPeriod { get; init; } = 14;

    public int RsiPeriod { get; init; } = 14;

    /// <summary>
    /// Minimum volatility expansion threshold expressed as ATR divided by close price.
    /// </summary>
    public decimal MinAtrPercent { get; init; } = 0.001m;

    /// <summary>
    /// Exclusive upper bound on RSI for long entries to avoid chasing overextended breakouts.
    /// </summary>
    public decimal RsiCeiling { get; init; } = 75m;

    /// <summary>
    /// Distance below the approximate entry price, in multiples of ATR-at-entry, for the stop exit.
    /// </summary>
    public decimal AtrStopMultiple { get; init; } = 2.5m;

    /// <summary>
    /// Number of full flat bars to wait after an exit before allowing a new entry.
    /// </summary>
    public int CooldownBars { get; init; } = 50;

    public decimal TradeSize { get; init; } = 0.5m;
}

/// <summary>
/// Long-only, volatility-gated Donchian breakout strategy.
/// </summary>
/// <remarks>
/// <para>
/// Enters long when the bar close breaks above the highest high of the previous
/// <see cref="DonchianVolBreakoutConfig.DonchianPeriod"/> bars (excluding the current bar),
/// volatility is elevated (<c>ATR / close &gt;= MinAtrPercent</c>), and RSI remains below
/// <see cref="DonchianVolBreakoutConfig.RsiCeiling"/>.
/// </para>
/// <para>
/// Exits the long position when the bar close falls below the lowest low of the previous
/// <see cref="DonchianVolBreakoutConfig.ExitPeriod"/> bars or drops below
/// <c>entryPrice - AtrStopMultiple * entryAtr</c>. The recorded <c>entryPrice</c> is approximated
/// from the triggering bar close when the market entry order is submitted (not the subsequent
/// fill price), and <c>entryAtr</c> is captured at the same bar. After an exit, the strategy
/// enforces a cooldown of <see cref="DonchianVolBreakoutConfig.CooldownBars"/> flat bars before
/// re-entering.
/// </para>
/// <para>
/// Rolling Donchian highs and lows are maintained internally rather than reading sub-values from
/// <c>DonchianChannel</c>, relying only on the decimal <c>Value</c> and <c>IsInitialized</c>
/// properties of <see cref="AverageTrueRange"/> and <see cref="RelativeStrengthIndex"/>.
/// </para>
/// </remarks>
public sealed class DonchianVolBreakout : Strategy<DonchianVolBreakoutConfig>
{
    private readonly AverageTrueRange _atr;
    private readonly RelativeStrengthIndex _rsi;
    private readonly Queue<decimal> _priorHighs;
    private readonly Queue<decimal> _priorLows;

    private Instrument? _instrument;
    private decimal? _entryPrice;
    private decimal? _entryAtr;
    private int _barsUntilReentry;

    public DonchianVolBreakout(DonchianVolBreakoutConfig config)
        : base(config)
    {
        ValidateConfig(config);

        _atr = new AverageTrueRange(config.AtrPeriod);
        _rsi = new RelativeStrengthIndex(config.RsiPeriod);
        _priorHighs = new Queue<decimal>(config.DonchianPeriod);
        _priorLows = new Queue<decimal>(config.ExitPeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            // Stop is only legal once startup has completed. Remain idle and
            // let the host end the strategy through the normal stop lifecycle.
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _rsi);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        decimal high = bar.High.Value;
        decimal low = bar.Low.Value;
        decimal close = bar.Close.Value;

        bool hasChannelHistory = _priorHighs.Count == Config.DonchianPeriod
            && _priorLows.Count == Config.ExitPeriod;

        decimal priorHighestHigh = 0m;
        decimal priorLowestLow = 0m;
        if (hasChannelHistory)
        {
            priorHighestHigh = Max(_priorHighs);
            priorLowestLow = Min(_priorLows);
        }

        // Update rolling buffers after reading prior levels so the current bar is excluded.
        PushRolling(_priorHighs, high, Config.DonchianPeriod);
        PushRolling(_priorLows, low, Config.ExitPeriod);

        if (!_atr.IsInitialized || !_rsi.IsInitialized || !hasChannelHistory || close <= 0m)
        {
            return;
        }

        decimal atr = _atr.Value;
        decimal rsi = _rsi.Value;

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            bool channelExit = close < priorLowestLow;
            decimal? stopPrice = _entryPrice is decimal entryPrice && _entryAtr is decimal entryAtr
                ? entryPrice - (Config.AtrStopMultiple * entryAtr)
                : null;
            bool stopExit = stopPrice is decimal stop && close < stop;

            if (channelExit || stopExit)
            {
                string reason = (channelExit, stopExit) switch
                {
                    (true, true) => "Donchian exit and ATR stop",
                    (true, false) => "Donchian exit",
                    _ => "ATR stop",
                };

                Log.LogInformation(
                    "Exit signal ({Reason}): close={Close} exitLow={ExitLow} stop={Stop} entryApprox={EntryPrice} entryAtr={EntryAtr}",
                    reason,
                    close,
                    priorLowestLow,
                    stopPrice,
                    _entryPrice,
                    _entryAtr);

                CloseAllPositions(Config.MarketKey);
                _entryPrice = null;
                _entryAtr = null;
                _barsUntilReentry = Config.CooldownBars;
            }

            return;
        }

        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            return;
        }

        if (_barsUntilReentry > 0)
        {
            _barsUntilReentry--;
            return;
        }

        decimal atrPercent = atr / close;
        if (close > priorHighestHigh && atrPercent >= Config.MinAtrPercent && rsi < Config.RsiCeiling)
        {
            decimal initialStop = close - (Config.AtrStopMultiple * atr);

            // Track approximate entry price from the signal bar close as documented.
            _entryPrice = close;
            _entryAtr = atr;

            Log.LogInformation(
                "Entry signal (Donchian breakout + volatility gate + RSI filter): close={Close} priorHigh={PriorHigh} atrPct={AtrPct:P4} rsi={Rsi:F2} qty={Qty} initialStop={Stop}",
                close,
                priorHighestHigh,
                atrPercent,
                rsi,
                Config.TradeSize,
                initialStop);

            SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(Config.TradeSize)));
        }
    }

    protected override void OnOrderFilled(OrderFilled e) =>
        Log.LogInformation("Filled {Side} {Qty} @ {Px} ({Liquidity})", e.OrderSide, e.LastQty, e.LastPx, e.LiquiditySide);

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
        _entryPrice = null;
        _entryAtr = null;
    }

    private static void ValidateConfig(DonchianVolBreakoutConfig config)
    {
        if (config.DonchianPeriod <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.DonchianPeriod, "DonchianPeriod must be positive.");
        }

        if (config.ExitPeriod <= 0 || config.ExitPeriod >= config.DonchianPeriod)
        {
            throw new ArgumentOutOfRangeException(
                nameof(config),
                config.ExitPeriod,
                "ExitPeriod must be positive and strictly less than DonchianPeriod.");
        }

        if (config.AtrPeriod <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.AtrPeriod, "AtrPeriod must be positive.");
        }

        if (config.RsiPeriod <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.RsiPeriod, "RsiPeriod must be positive.");
        }

        if (config.MinAtrPercent < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.MinAtrPercent, "MinAtrPercent cannot be negative.");
        }

        if (config.RsiCeiling <= 0m || config.RsiCeiling > 100m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.RsiCeiling, "RsiCeiling must be in (0, 100].");
        }

        if (config.AtrStopMultiple <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.AtrStopMultiple, "AtrStopMultiple must be positive.");
        }

        if (config.CooldownBars < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.CooldownBars, "CooldownBars cannot be negative.");
        }

        if (config.TradeSize <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.TradeSize, "TradeSize must be positive.");
        }
    }

    private static void PushRolling(Queue<decimal> buffer, decimal value, int capacity)
    {
        if (buffer.Count == capacity)
        {
            buffer.Dequeue();
        }

        buffer.Enqueue(value);
    }

    private static decimal Max(Queue<decimal> values)
    {
        decimal max = decimal.MinValue;
        foreach (decimal value in values)
        {
            if (value > max)
            {
                max = value;
            }
        }

        return max;
    }

    private static decimal Min(Queue<decimal> values)
    {
        decimal min = decimal.MaxValue;
        foreach (decimal value in values)
        {
            if (value < min)
            {
                min = value;
            }
        }

        return min;
    }
}
