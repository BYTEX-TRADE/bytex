using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Driftwork.Strategies;

public sealed record IchimokuDonchianBreakoutConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int ConversionPeriod { get; init; } = 9;

    public int BasePeriod { get; init; } = 26;

    public int SpanBPeriod { get; init; } = 52;

    public int DonchianPeriod { get; init; } = 20;

    public int AtrPeriod { get; init; } = 14;

    public int AdxPeriod { get; init; } = 14;

    public decimal MinAdx { get; init; } = 18m;

    public decimal RiskPerTradeFraction { get; init; } = 0.015m;

    public decimal MaxAllocationFraction { get; init; } = 0.65m;

    public decimal FeeBufferFraction { get; init; } = 0.002m;

    public decimal StopAtrMultiple { get; init; } = 3.0m;

    public decimal ChandelierAtrMultiple { get; init; } = 2.8m;

    public decimal BreakevenTriggerR { get; init; } = 1.5m;

    public int CooldownBars { get; init; } = 3;
}

/// <summary>
/// Long-only Ichimoku Cloud + Donchian Channel breakout strategy using decimal arithmetic.
/// Enters when price breaks above the prior 20-bar Donchian high above a bullish Ichimoku cloud
/// (ConversionLine > BaseLine, close > CloudTop, SpanAAhead > SpanBAhead) with ADX trend strength,
/// and trails exits with a Chandelier ATR stop and Ichimoku BaseLine breakdown protection.
/// </summary>
public sealed class IchimokuDonchianBreakout : Strategy<IchimokuDonchianBreakoutConfig>
{
    private readonly Ichimoku _ichimoku;
    private readonly DonchianChannel _donchian;
    private readonly AverageTrueRange _atr;
    private readonly AverageDirectionalIndex _adx;

    private Instrument? _instrument;
    private int _cooldownRemaining;
    private bool _entryPending;
    private bool _exitPending;
    private decimal _entryPrice;
    private decimal _initialRisk;
    private decimal _highestHighSinceEntry;
    private decimal _trailingStop;

    public IchimokuDonchianBreakout(IchimokuDonchianBreakoutConfig config)
        : base(config)
    {
        _ichimoku = new Ichimoku(config.ConversionPeriod, config.BasePeriod, config.SpanBPeriod);
        _donchian = new DonchianChannel(config.DonchianPeriod, excludeCurrent: true);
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

        RegisterIndicatorForBars(Config.CandleSeries, _ichimoku);
        RegisterIndicatorForBars(Config.CandleSeries, _donchian);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _adx);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _ichimoku.Reset();
        _donchian.Reset();
        _atr.Reset();
        _adx.Reset();
        _cooldownRemaining = 0;
        ResetTradeState();
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        if (!_ichimoku.IsInitialized || !_donchian.IsInitialized || !_atr.IsInitialized || !_adx.IsInitialized)
        {
            return;
        }

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
        }

        decimal close = bar.Close.Value;
        decimal high = bar.High.Value;
        decimal low = bar.Low.Value;

        if (!Portfolio.IsFlat(Config.MarketKey) && !_exitPending)
        {
            ManageOpenPosition(close, high, low);
        }
        else if (Portfolio.IsFlat(Config.MarketKey) && !_entryPending && _cooldownRemaining == 0)
        {
            EvaluateEntry(close);
        }
    }

    private void ManageOpenPosition(decimal close, decimal high, decimal low)
    {
        if (high > _highestHighSinceEntry)
        {
            _highestHighSinceEntry = high;
        }

        if (_atr.Value > 0m)
        {
            decimal chandelier = _highestHighSinceEntry - (Config.ChandelierAtrMultiple * _atr.Value);
            if (chandelier > _trailingStop)
            {
                _trailingStop = chandelier;
            }

            if (_initialRisk > 0m && (close - _entryPrice) >= Config.BreakevenTriggerR * _initialRisk && _entryPrice > _trailingStop)
            {
                _trailingStop = _entryPrice;
            }
        }

        bool stopHit = close <= _trailingStop || low <= _trailingStop;
        bool cloudLost = close < _ichimoku.CloudBottom && _ichimoku.ConversionLine < _ichimoku.BaseLine;

        if (stopHit || cloudLost)
        {
            _exitPending = true;
            CloseAllPositions(Config.MarketKey);
        }
    }

    private void EvaluateEntry(decimal close)
    {
        bool bullishCloud = close > _ichimoku.CloudTop
            && _ichimoku.ConversionLine > _ichimoku.BaseLine
            && _ichimoku.SpanAAhead > _ichimoku.SpanBAhead;

        bool trendStrength = _adx.Value >= Config.MinAdx && _adx.PlusDi > _adx.MinusDi;
        bool donchianBreakout = close > _donchian.Upper;

        if (!bullishCloud || !trendStrength || !donchianBreakout)
        {
            return;
        }

        Quantity? size = CalculateEntrySize(close);
        if (size is not { } qty)
        {
            return;
        }

        _entryPending = true;
        SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, qty));
    }

    private Quantity? CalculateEntrySize(decimal price)
    {
        if (_instrument is null || price <= 0m || _atr.Value <= 0m)
        {
            return null;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        decimal freeQuote = account?.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? 0m;
        if (freeQuote <= 0m)
        {
            return null;
        }

        decimal stopDistance = Config.StopAtrMultiple * _atr.Value;
        if (stopDistance <= 0m)
        {
            return null;
        }

        decimal riskBudget = freeQuote * Config.RiskPerTradeFraction;
        decimal riskQty = riskBudget / stopDistance;
        decimal maxNotional = freeQuote * Config.MaxAllocationFraction * (1m - Config.FeeBufferFraction);
        decimal capQty = maxNotional / price;

        Quantity qty = _instrument.MakeQuantity(Math.Min(riskQty, capQty));
        if (qty.IsZero)
        {
            return null;
        }

        if (_instrument.MinQuantity is { } minQty && qty < minQty)
        {
            return null;
        }

        if (_instrument.MinNotional is { } minNotional && _instrument.NotionalValue(qty, _instrument.MakePrice(price)).Amount < minNotional.Amount)
        {
            return null;
        }

        return qty;
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.OrderSide == OrderSide.Buy)
        {
            _entryPending = false;
            _entryPrice = e.LastPx.Value;
            _highestHighSinceEntry = _entryPrice;
            _initialRisk = _atr.Value > 0m ? Config.StopAtrMultiple * _atr.Value : _entryPrice * 0.05m;
            _trailingStop = _entryPrice - _initialRisk;
            Log.LogInformation("Opened long {Qty} @ {Px}, initialStop={Stop:F4}", e.LastQty, e.LastPx, _trailingStop);
        }
        else
        {
            _exitPending = false;
            Log.LogInformation("Closed long {Qty} @ {Px}", e.LastQty, e.LastPx);
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        _entryPending = false;
        _exitPending = false;
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        _entryPending = false;
        _exitPending = false;
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.RealizedPnl.Amount < 0m)
        {
            _cooldownRemaining = Config.CooldownBars;
        }

        ResetTradeState();
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }

    private void ResetTradeState()
    {
        _entryPending = false;
        _exitPending = false;
        _entryPrice = 0m;
        _initialRisk = 0m;
        _highestHighSinceEntry = 0m;
        _trailingStop = 0m;
    }
}
