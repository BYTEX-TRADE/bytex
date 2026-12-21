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

namespace StarryuB.BandFade;

/// <summary>
/// Configuration for <see cref="BandFade"/>.
/// </summary>
public sealed record BandFadeConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Bollinger period on typical price.</summary>
    public int BandPeriod { get; init; } = 20;

    /// <summary>Bollinger band width in standard deviations.</summary>
    public decimal BandWidth { get; init; } = 2m;

    /// <summary>ADX period used for the range-regime gate.</summary>
    public int AdxPeriod { get; init; } = 14;

    /// <summary>ADX at or below this value counts as a range (non-trending) regime.</summary>
    public decimal MaxAdx { get; init; } = 20m;

    /// <summary>RSI period for the exhaustion filter.</summary>
    public int RsiPeriod { get; init; } = 3;

    /// <summary>Long entry needs RSI at or below this level.</summary>
    public decimal RsiEntryLow { get; init; } = 15m;

    /// <summary>Short entry needs RSI at or above this level.</summary>
    public decimal RsiEntryHigh { get; init; } = 85m;

    /// <summary>Whether the strategy takes the short side as well as the long side.</summary>
    public bool AllowShorts { get; init; }

    /// <summary>ATR period for the stop and target distances.</summary>
    public int AtrPeriod { get; init; } = 14;

    /// <summary>Stop distance as a multiple of ATR at entry.</summary>
    public decimal StopAtrMultiple { get; init; } = 1.5m;

    /// <summary>Profit target as a multiple of ATR at entry.</summary>
    public decimal TargetAtrMultiple { get; init; } = 1m;

    /// <summary>Close the trade after this many bars even if neither target nor stop was hit.</summary>
    public int MaxHoldBars { get; init; } = 60;

    /// <summary>Size of one entry, in the instrument's base quantity.</summary>
    public decimal TradeSize { get; init; } = 0.25m;
}

/// <summary>
/// Band fade. Buys a close below the lower Bollinger band and sells a close above the upper
/// band, but only while ADX says the market is ranging and a short RSI is at an extreme. The
/// trade closes at an ATR target, at an ATR stop, or on a time stop.
/// </summary>
/// <remarks>
/// The strategy keeps its own position and entry price from fills instead of reading the
/// portfolio, because a cash account reports the base-currency balance rather than the traded
/// delta.
/// </remarks>
public sealed class BandFade : Strategy<BandFadeConfig>
{
    private readonly BollingerBands _bands;
    private readonly AverageDirectionalIndex _adx;
    private readonly RelativeStrengthIndex _rsi;
    private readonly AverageTrueRange _atr;

    private Instrument? _instrument;
    private decimal _position;
    private decimal _entryPrice;
    private int _barsInTrade;
    private bool _entryPending;
    private bool _exitPending;

    public BandFade(BandFadeConfig config)
        : base(config)
    {
        _bands = new BollingerBands(config.BandPeriod, config.BandWidth);
        _adx = new AverageDirectionalIndex(config.AdxPeriod);
        _rsi = new RelativeStrengthIndex(config.RsiPeriod);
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

        RegisterIndicatorForBars(Config.CandleSeries, _bands);
        RegisterIndicatorForBars(Config.CandleSeries, _adx);
        RegisterIndicatorForBars(Config.CandleSeries, _rsi);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || !_bands.IsInitialized || !_adx.IsInitialized || !_rsi.IsInitialized || !_atr.IsInitialized)
        {
            return;
        }

        decimal close = bar.Close.Value;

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

            bool timeStop = _barsInTrade >= Config.MaxHoldBars;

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

        if (_entryPending || _adx.Value > Config.MaxAdx)
        {
            return;
        }

        if (close < _bands.Lower && _rsi.Value <= Config.RsiEntryLow)
        {
            _entryPending = true;
            SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(Config.TradeSize)));
        }
        else if (Config.AllowShorts && close > _bands.Upper && _rsi.Value >= Config.RsiEntryHigh)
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
public sealed class BandFadePlugin : IPlugin
{
    public string Id => "community.starryub.band-fade";

    public string Version => typeof(BandFadePlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
    }
}
