using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Webin.Community;

public sealed record VolTargetDonchianTrendConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int EntryChannelPeriod { get; init; } = 20;

    public int ExitChannelPeriod { get; init; } = 10;

    public int MacroEmaPeriod { get; init; } = 100;

    public int AtrPeriod { get; init; } = 14;

    public int AdxPeriod { get; init; } = 14;

    public decimal MinAdx { get; init; } = 18m;

    public decimal RiskPerTradeFraction { get; init; } = 0.015m;

    public decimal MaxPositionFraction { get; init; } = 0.50m;

    public decimal InitialStopAtr { get; init; } = 3.0m;

    public decimal TightTrailAtr { get; init; } = 2.0m;

    public decimal TightenAfterR { get; init; } = 1.5m;

    public int LossCooldownBars { get; init; } = 4;
}

/// <summary>
/// Volatility-targeted asymmetric Donchian trend-following strategy with an adaptive Chandelier trailing exit.
/// All sizing and risk levels use exact decimal arithmetic and instrument increments.
/// </summary>
public sealed class VolTargetDonchianTrend : Strategy<VolTargetDonchianTrendConfig>
{
    private readonly DonchianChannel _entryChannel;
    private readonly DonchianChannel _exitChannel;
    private readonly ExponentialMovingAverage _macroEma;
    private readonly AverageTrueRange _atr;
    private readonly AverageDirectionalIndex _adx;

    private Instrument? _instrument;
    private decimal _entryPrice;
    private decimal _initialRiskPerUnit;
    private decimal _highestCloseSinceEntry;
    private decimal _activeStopPrice;
    private int _cooldownRemaining;

    public VolTargetDonchianTrend(VolTargetDonchianTrendConfig config)
        : base(config)
    {
        _entryChannel = new DonchianChannel(config.EntryChannelPeriod, excludeCurrent: true);
        _exitChannel = new DonchianChannel(config.ExitChannelPeriod, excludeCurrent: true);
        _macroEma = new ExponentialMovingAverage(config.MacroEmaPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _adx = new AverageDirectionalIndex(config.AdxPeriod);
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

        RegisterIndicatorForBars(Config.CandleSeries, _entryChannel);
        RegisterIndicatorForBars(Config.CandleSeries, _exitChannel);
        RegisterIndicatorForBars(Config.CandleSeries, _macroEma);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _adx);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null
            || !_entryChannel.IsInitialized
            || !_exitChannel.IsInitialized
            || !_macroEma.IsInitialized
            || !_atr.IsInitialized
            || !_adx.IsInitialized)
        {
            return;
        }

        decimal close = bar.Close.Value;
        decimal atr = _atr.Value;
        if (atr <= 0m)
        {
            return;
        }

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            ManageLongPosition(close, atr);
            return;
        }

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
            return;
        }

        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            return;
        }

        bool breakout = close > _entryChannel.Upper;
        bool macroAligned = close > _macroEma.Value;
        bool trendConfirmed = _adx.Value >= Config.MinAdx && _adx.PlusDi > _adx.MinusDi;

        if (!breakout || !macroAligned || !trendConfirmed)
        {
            return;
        }

        Quantity? quantity = ComputeVolatilityTargetedQuantity(close, atr);
        if (quantity is null)
        {
            return;
        }

        SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, quantity.Value));
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.OrderSide == OrderSide.Buy)
        {
            _entryPrice = e.LastPx.Value;
            _initialRiskPerUnit = Config.InitialStopAtr * _atr.Value;
            _highestCloseSinceEntry = _entryPrice;
            _activeStopPrice = _entryPrice - _initialRiskPerUnit;
        }
        else if (e.OrderSide == OrderSide.Sell)
        {
            if (e.LastPx.Value < _entryPrice)
            {
                _cooldownRemaining = Config.LossCooldownBars;
            }

            _entryPrice = 0m;
            _initialRiskPerUnit = 0m;
            _highestCloseSinceEntry = 0m;
            _activeStopPrice = 0m;
        }

        Log.LogInformation("Filled {Side} {Qty} @ {Px} ({Liquidity})", e.OrderSide, e.LastQty, e.LastPx, e.LiquiditySide);
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }

    private void ManageLongPosition(decimal close, decimal atr)
    {
        if (close > _highestCloseSinceEntry)
        {
            _highestCloseSinceEntry = close;
        }

        decimal rMultiple = _initialRiskPerUnit > 0m ? (close - _entryPrice) / _initialRiskPerUnit : 0m;
        decimal trailMult = rMultiple >= Config.TightenAfterR ? Config.TightTrailAtr : Config.InitialStopAtr;
        decimal candidateStop = _highestCloseSinceEntry - (trailMult * atr);
        if (candidateStop > _activeStopPrice)
        {
            _activeStopPrice = candidateStop;
        }

        bool chandelierBroken = close <= _activeStopPrice;
        bool exitChannelBroken = close < _exitChannel.Lower;
        if (chandelierBroken || exitChannelBroken)
        {
            CloseAllPositions(Config.MarketKey);
        }
    }

    private Quantity? ComputeVolatilityTargetedQuantity(decimal close, decimal atr)
    {
        if (_instrument is null || close <= 0m)
        {
            return null;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        Money? freeQuote = account?.BalanceFree(_instrument.QuoteCurrency);
        if (freeQuote is null || freeQuote.Value.Amount <= 0m)
        {
            return null;
        }

        decimal equity = freeQuote.Value.Amount;
        decimal stopDistance = Config.InitialStopAtr * atr;
        if (stopDistance <= 0m)
        {
            return null;
        }

        decimal riskSizedQty = (equity * Config.RiskPerTradeFraction) / stopDistance;
        decimal maxNotionalQty = (equity * Config.MaxPositionFraction) / close;
        decimal targetQty = Math.Min(riskSizedQty, maxNotionalQty);

        decimal step = _instrument.SizeIncrement.Value;
        decimal steppedQty = step > 0m ? Math.Floor(targetQty / step) * step : targetQty;
        if (steppedQty <= 0m)
        {
            return null;
        }

        Quantity quantity = _instrument.MakeQuantity(steppedQty, roundDown: true);
        if (_instrument.MinQuantity is { } minQty && quantity.Value < minQty.Value)
        {
            return null;
        }

        return quantity;
    }
}
