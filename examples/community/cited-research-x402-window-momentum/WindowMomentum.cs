using System.Collections.Generic;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Zgb2o0.WindowMomentum;

/// <summary>
/// Configuration for <see cref="WindowMomentum"/>.
/// </summary>
public sealed record WindowMomentumConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>How many bars make one measurement window. 60 on one-minute bars is one hour.</summary>
    public int LookbackBars { get; init; } = 60;

    /// <summary>The window's move must exceed this many ATRs to count as momentum.</summary>
    public decimal MoveAtrMultiple { get; init; } = 1.5m;

    /// <summary>ATR period for the threshold, the stop and the target.</summary>
    public int AtrPeriod { get; init; } = 14;

    /// <summary>Stop distance in ATRs.</summary>
    public decimal StopAtrMultiple { get; init; } = 2m;

    /// <summary>Target distance in ATRs.</summary>
    public decimal TargetAtrMultiple { get; init; } = 2m;

    /// <summary>Close the trade after this many bars.</summary>
    public int HoldBars { get; init; } = 60;

    /// <summary>Size of one entry, in the instrument's base quantity.</summary>
    public decimal TradeSize { get; init; } = 0.25m;

    /// <summary>Whether the strategy takes the short side as well as the long side.</summary>
    public bool AllowShorts { get; init; } = true;
}

/// <summary>
/// Hourly momentum. Every window of <see cref="WindowMomentumConfig.LookbackBars"/> bars it measures
/// how far price moved. If the move is larger than a multiple of ATR it trades in that direction
/// for the next window, with an ATR stop, an ATR target and a time stop.
/// </summary>
/// <remarks>
/// The strategy tracks its own position and entry price from fills. A cash account reports the
/// base-currency balance, not the traded delta.
/// </remarks>
public sealed class WindowMomentum : Strategy<WindowMomentumConfig>
{
    private readonly AverageTrueRange _atr;
    private readonly Queue<decimal> _closes = new();

    private Instrument? _instrument;
    private decimal _position;
    private decimal _entryPrice;
    private int _barsInTrade;
    private int _barsSinceCheck;
    private bool _entryPending;
    private bool _exitPending;

    public WindowMomentum(WindowMomentumConfig config)
        : base(config)
    {
        _atr = new AverageTrueRange(config.AtrPeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || !_atr.IsInitialized)
        {
            return;
        }

        decimal close = bar.Close.Value;
        _closes.Enqueue(close);
        while (_closes.Count > Config.LookbackBars + 1)
        {
            _closes.Dequeue();
        }

        if (_position != 0m)
        {
            _barsInTrade++;

            bool atTarget = _atr.Value > 0m &&
                (_position > 0m
                    ? close >= _entryPrice + (Config.TargetAtrMultiple * _atr.Value)
                    : close <= _entryPrice - (Config.TargetAtrMultiple * _atr.Value));

            bool atStop = _atr.Value > 0m &&
                (_position > 0m
                    ? close <= _entryPrice - (Config.StopAtrMultiple * _atr.Value)
                    : close >= _entryPrice + (Config.StopAtrMultiple * _atr.Value));

            bool timeStop = _barsInTrade >= Config.HoldBars;

            if (!_exitPending && (atTarget || atStop || timeStop))
            {
                _exitPending = true;
                Log.LogInformation(
                    "Exit {Reason} at {Close} (entry {Entry}, bars {Bars}, position {Position})",
                    atStop ? "stop" : timeStop ? "time" : "target",
                    close,
                    _entryPrice,
                    _barsInTrade,
                    _position);
                CloseAllPositions(Config.MarketKey);
            }

            return;
        }

        _barsSinceCheck++;

        if (_entryPending || _barsSinceCheck < Config.LookbackBars || _closes.Count < Config.LookbackBars + 1 || _atr.Value <= 0m)
        {
            return;
        }

        _barsSinceCheck = 0;
        decimal oldest = _closes.Peek();
        decimal move = close - oldest;
        decimal threshold = Config.MoveAtrMultiple * _atr.Value;

        if (move > threshold)
        {
            _entryPending = true;
            SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(Config.TradeSize)));
        }
        else if (Config.AllowShorts && move < -threshold)
        {
            _entryPending = true;
            SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Sell, _instrument.MakeQuantity(Config.TradeSize)));
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        decimal filled = e.LastQty.Value;
        decimal signed = e.OrderSide == OrderSide.Buy ? filled : -filled;

        if (_position == 0m)
        {
            _position = signed;
            _entryPrice = e.LastPx.Value;
            _barsInTrade = 0;
            _entryPending = false;
        }
        else if (Math.Sign(signed) != Math.Sign(_position))
        {
            decimal remaining = _position + signed;
            _position = Math.Abs(remaining) < 0.0000001m ? 0m : remaining;
            if (_position == 0m)
            {
                _entryPrice = 0m;
                _barsInTrade = 0;
                _exitPending = false;
            }
        }
        else
        {
            _position += signed;
        }

        Log.LogInformation("Filled {Side} {Qty} @ {Px} -> position {Position}", e.OrderSide, e.LastQty, e.LastPx, _position);
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        _entryPending = false;
        _exitPending = false;
        base.OnOrderRejected(e);
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        _entryPending = false;
        base.OnOrderCanceled(e);
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }
}

/// <summary>
/// Makes the strategy discoverable when the assembly is loaded with --plugins.
/// </summary>
public sealed class WindowMomentumPlugin : IPlugin
{
    public string Id => "community.zgb2o0.window-momentum";

    public string Version => typeof(WindowMomentumPlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
    }
}
