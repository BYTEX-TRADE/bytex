using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace CommunityStrategies;

public sealed record SqueezeReleaseRejectionConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }
    public required CandleSeries CandleSeries { get; init; }
    public decimal SqueezeWidth { get; init; } = 0.02m;
    public int SqueezeBars { get; init; } = 30;
    public decimal AdxFloor { get; init; } = 20m;
    public decimal TradeSize { get; init; } = 0.05m;
    public decimal StopAtrBuffer { get; init; } = 0.5m;
    public decimal TargetR { get; init; } = 2m;
    public int TimeStopBars { get; init; } = 240;
    public int CooldownBars { get; init; } = 60;
    public decimal DailyLossLimitUsdt { get; init; } = 20_000m;
}

/// <summary>
/// Long only volatility compression release. Bollinger width must stay at or
/// below the squeeze threshold for the configured hold, then a bullish
/// pin bar must close above the band middle while ADX is at or above
/// its floor and plus DI is above minus DI. Entry is a market bracket with a
/// stop under the lower band buffered by ATR and a target at the configured
/// R multiple. A time stop, a cooldown after a losing close, and a daily
/// realised loss limit gate re-entry.
/// </summary>
public sealed class SqueezeReleaseRejection : Strategy<SqueezeReleaseRejectionConfig>
{
    private readonly BollingerBands _bb = new(20, 2m);
    private readonly AverageDirectionalIndex _adx = new(14);
    private readonly AverageTrueRange _atr = new(14);
    private Instrument? _instrument;
    private int _squeezeCount;
    private long _barIndex;
    private long _cooldownUntil;
    private long _openedAtBar = -1;
    private DateOnly _day;
    private decimal _dayRealisedPnl;

    public SqueezeReleaseRejection(SqueezeReleaseRejectionConfig config) : base(config)
    {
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

        RegisterIndicatorForBars(Config.CandleSeries, _bb);
        RegisterIndicatorForBars(Config.CandleSeries, _adx);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        _barIndex++;
        DateOnly day = DateOnly.FromDateTime(bar.EventTime.ToDateTimeUtc());
        if (day != _day)
        {
            _day = day;
            _dayRealisedPnl = 0m;
        }

        bool wasLong = Portfolio.IsNetLong(Config.MarketKey);
        if (wasLong && _openedAtBar >= 0 && _barIndex - _openedAtBar >= Config.TimeStopBars)
        {
            CloseAllPositions(Config.MarketKey);
            _openedAtBar = -1;
        }

        if (_bb.IsInitialized && _bb.Width <= Config.SqueezeWidth)
        {
            _squeezeCount++;
        }
        else
        {
            _squeezeCount = 0;
        }

        decimal range = bar.High.Value - bar.Low.Value;
        bool bullishPinBar = range > 0m
            && Math.Abs(bar.Close.Value - bar.Open.Value) / range <= 0.4m
            && (Math.Min(bar.Open.Value, bar.Close.Value) - bar.Low.Value) / range >= 0.5m;

        if (_instrument is null || !_bb.IsInitialized || !_adx.IsInitialized || !_atr.IsInitialized)
        {
            return;
        }

        bool entry = _squeezeCount >= Config.SqueezeBars
            && bullishPinBar
            && bar.Close.Value > _bb.Middle
            && _adx.Value >= Config.AdxFloor
            && _adx.PlusDi > _adx.MinusDi
            && _barIndex >= _cooldownUntil
            && _dayRealisedPnl > -Config.DailyLossLimitUsdt
            && Portfolio.IsFlat(Config.MarketKey);
        if (!entry)
        {
            return;
        }

        decimal stop = _bb.Lower - Config.StopAtrBuffer * _atr.Value;
        decimal risk = bar.Close.Value - stop;
        if (risk <= 0m)
        {
            return;
        }

        decimal target = bar.Close.Value + Config.TargetR * risk;
        SubmitOrderList(OrderFactory.BracketOrder(
            Config.MarketKey,
            OrderSide.Buy,
            _instrument.MakeQuantity(Config.TradeSize),
            _instrument.MakePrice(stop),
            _instrument.MakePrice(target)));
        _openedAtBar = _barIndex;
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        _dayRealisedPnl += e.RealizedPnl.Amount;
        _openedAtBar = -1;
        if (e.RealizedPnl.Amount < 0m)
        {
            _cooldownUntil = _barIndex + Config.CooldownBars;
        }
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }
}

