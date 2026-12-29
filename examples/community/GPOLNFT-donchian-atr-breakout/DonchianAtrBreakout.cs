using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace GPOLNFT.Strategies;

public sealed record DonchianAtrConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int DonchianPeriod { get; init; } = 20;

    public int TrendEmaPeriod { get; init; } = 50;

    public int AtrPeriod { get; init; } = 14;

    public decimal MinAtrRatio { get; init; } = 0.0025m;

    public decimal RiskPercent { get; init; } = 0.01m;

    public decimal MaxBalancePercent { get; init; } = 0.25m;

    public decimal StopAtrMultiple { get; init; } = 2.0m;

    public decimal TakeProfitR { get; init; } = 2.5m;

    public int CooldownBars { get; init; } = 4;
}

/// <summary>
/// Volatility-filtered Donchian breakout strategy with ATR risk sizing,
/// R-multiple profit targets, and breakeven trailing.
/// </summary>
public sealed class DonchianAtrBreakout : Strategy<DonchianAtrConfig>
{
    private readonly DonchianChannel _donchian;
    private readonly ExponentialMovingAverage _trendEma;
    private readonly AverageTrueRange _atr;

    private Instrument? _instrument;
    private decimal _prevUpper;
    private bool _hasPrevUpper;
    private decimal _entryPrice;
    private decimal _stopPrice;
    private decimal _targetPrice;
    private decimal _initialRisk;
    private int _cooldownRemaining;

    public DonchianAtrBreakout(DonchianAtrConfig config)
        : base(config)
    {
        _donchian = new DonchianChannel(config.DonchianPeriod);
        _trendEma = new ExponentialMovingAverage(config.TrendEmaPeriod);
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

        RegisterIndicatorForBars(Config.CandleSeries, _donchian);
        RegisterIndicatorForBars(Config.CandleSeries, _trendEma);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || !_donchian.IsInitialized || !_trendEma.IsInitialized || !_atr.IsInitialized)
        {
            return;
        }

        decimal close = bar.Close.Value;
        decimal atrValue = _atr.Value;

        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            ManageOpenPosition(bar, close);
            _prevUpper = _donchian.Upper;
            _hasPrevUpper = true;
            return;
        }

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
            _prevUpper = _donchian.Upper;
            _hasPrevUpper = true;
            return;
        }

        if (!_hasPrevUpper || atrValue <= 0m || close <= 0m)
        {
            _prevUpper = _donchian.Upper;
            _hasPrevUpper = true;
            return;
        }

        bool breakout = close > _prevUpper;
        bool uptrend = close > _trendEma.Value;
        bool sufficientVolatility = (atrValue / close) >= Config.MinAtrRatio;

        if (breakout && uptrend && sufficientVolatility)
        {
            decimal qty = ComputePositionSize(close, atrValue);
            if (qty > 0m)
            {
                _initialRisk = Config.StopAtrMultiple * atrValue;
                SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(qty)));
            }
        }

        _prevUpper = _donchian.Upper;
        _hasPrevUpper = true;
    }

    private void ManageOpenPosition(Bar bar, decimal close)
    {
        if (_entryPrice <= 0m || _initialRisk <= 0m)
        {
            return;
        }

        decimal low = bar.Low.Value;
        decimal high = bar.High.Value;

        if (low <= _stopPrice || high >= _targetPrice || close < _trendEma.Value)
        {
            CloseAllPositions(Config.MarketKey);
            ResetTradeState();
            _cooldownRemaining = Config.CooldownBars;
            return;
        }

        // Move stop to breakeven + 0.25R once +1.0R unrealized profit is reached.
        if (high >= _entryPrice + _initialRisk)
        {
            decimal lockInStop = _entryPrice + (0.25m * _initialRisk);
            if (lockInStop > _stopPrice)
            {
                _stopPrice = lockInStop;
            }
        }
    }

    private decimal ComputePositionSize(decimal price, decimal atrValue)
    {
        if (_instrument is null)
        {
            return 0m;
        }

        var account = Portfolio.Account(Config.MarketKey.Venue);
        if (account is null)
        {
            return 0m;
        }

        Money? freeBalance = account.BalanceFree(_instrument.QuoteCurrency);
        decimal quoteBalance = freeBalance?.Amount ?? 0m;
        if (quoteBalance <= 0m)
        {
            return 0m;
        }

        decimal riskAmount = quoteBalance * Config.RiskPercent;
        decimal stopDistance = Config.StopAtrMultiple * atrValue;
        decimal rawQty = riskAmount / stopDistance;

        decimal maxNotional = quoteBalance * Config.MaxBalancePercent;
        decimal maxQty = maxNotional / price;
        decimal finalQty = Math.Min(rawQty, maxQty);

        if (_instrument.MinQuantity is { } minQty && finalQty < minQty.Value)
        {
            return 0m;
        }

        return finalQty;
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        Log.LogInformation("Filled {Side} {Qty} @ {Px} ({Liquidity})", e.OrderSide, e.LastQty, e.LastPx, e.LiquiditySide);

        if (e.OrderSide == OrderSide.Buy)
        {
            _entryPrice = e.LastPx.Value;
            _stopPrice = _entryPrice - _initialRisk;
            _targetPrice = _entryPrice + (Config.TakeProfitR * _initialRisk);
        }
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
        ResetTradeState();
    }

    private void ResetTradeState()
    {
        _entryPrice = 0m;
        _stopPrice = 0m;
        _targetPrice = 0m;
        _initialRisk = 0m;
    }
}
