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

namespace Ngrey9.KeltnerEfficiencyBreakout;

/// <summary>
/// Long-only volatility-expansion breakout strategy combining a Keltner channel breakout,
/// a Kaufman-style exact-decimal directional Efficiency Ratio regime filter, an EMA macro
/// trend slope filter, ATR-calibrated risk sizing, a ratcheting Chandelier trailing stop,
/// a loss-triggered cooldown, and a UTC daily realized-loss circuit breaker.
/// </summary>
public sealed class KeltnerEfficiencyBreakoutStrategy : Strategy<KeltnerEfficiencyConfig>
{
    private readonly KeltnerChannel _keltner;
    private readonly AverageTrueRange _atr;
    private readonly ExponentialMovingAverage _trendEma;
    private readonly Queue<decimal> _closeWindow = new();

    private Instrument? _instrument;
    private decimal? _previousTrendEma;
    private long _barIndex;
    private long _cooldownUntilBar;

    private bool _entryPending;
    private bool _exitPending;
    private decimal _entryPrice;
    private decimal _peakPrice;
    private decimal _activeStop;
    private decimal _takeProfitPrice;
    private int _barsInPosition;

    private DateOnly? _currentUtcDay;
    private decimal _dailyRealizedPnl;
    private decimal _dayStartEquity;

    public KeltnerEfficiencyBreakoutStrategy(KeltnerEfficiencyConfig config)
        : base(config)
    {
        IReadOnlyList<string> errors = config.Validate();
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", errors), nameof(config));
        }

        _keltner = new KeltnerChannel(config.KeltnerPeriod, config.KeltnerBandMultiple, config.AtrPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _trendEma = new ExponentialMovingAverage(config.TrendEmaPeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found in cache; strategy will remain idle.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _keltner);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _trendEma);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _closeWindow.Clear();
        _previousTrendEma = null;
        _barIndex = 0;
        _cooldownUntilBar = 0;
        ResetPositionTracking();
        _currentUtcDay = null;
        _dailyRealizedPnl = 0m;
        _dayStartEquity = 0m;
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        _barIndex++;
        UpdateUtcDayWindow(bar.EventTime);
        decimal? efficiencyRatio = UpdateEfficiencyRatio(bar.Close.Value);
        decimal? priorTrend = _previousTrendEma;
        if (_trendEma.IsInitialized)
        {
            _previousTrendEma = _trendEma.Value;
        }

        if (!_keltner.IsInitialized || !_atr.IsInitialized || !_trendEma.IsInitialized
            || efficiencyRatio is null || priorTrend is null || _atr.Value <= 0m)
        {
            return;
        }

        Position? openPosition = Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId).FirstOrDefault();
        if (openPosition is not null && openPosition.IsLong)
        {
            ManageOpenLong(bar, openPosition, efficiencyRatio.Value);
            return;
        }

        if (_entryPending || _exitPending || !Portfolio.IsFlat(Config.MarketKey))
        {
            return;
        }

        if (_barIndex < _cooldownUntilBar || IsDailyLossBreached())
        {
            return;
        }

        bool breakout = bar.Close.Value > _keltner.Upper;
        bool trendAligned = bar.Close.Value > _trendEma.Value && _trendEma.Value > priorTrend.Value;
        bool efficientRegime = efficiencyRatio.Value >= Config.MinEfficiencyRatio;
        if (!breakout || !trendAligned || !efficientRegime)
        {
            return;
        }

        Quantity? quantity = ComputePositionSize(bar.Close.Value, _atr.Value);
        if (quantity is null)
        {
            return;
        }

        _entryPending = true;
        MarketOrder entryOrder = OrderFactory.Market(
            Config.MarketKey,
            OrderSide.Buy,
            quantity.Value,
            TimeInForce.Gtc,
            tags: ["entry:keltner-er"]);
        SubmitOrder(entryOrder);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        if (e.OrderSide == OrderSide.Buy)
        {
            if (Cache.Order(e.ClientOrderId) is not { IsOpen: true })
            {
                _entryPending = false;
            }

            if (_entryPrice <= 0m)
            {
                _entryPrice = e.LastPx.Value;
                _peakPrice = e.LastPx.Value;
                decimal atr = _atr.Value > 0m ? _atr.Value : e.LastPx.Value * 0.005m;
                _activeStop = e.LastPx.Value - (Config.InitialStopAtrMultiple * atr);
                _takeProfitPrice = e.LastPx.Value + (Config.TakeProfitAtrMultiple * atr);
                _barsInPosition = 0;
            }
        }
        else if (e.OrderSide == OrderSide.Sell && Cache.Order(e.ClientOrderId) is not { IsOpen: true })
        {
            _exitPending = false;
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        _entryPending = false;
        _exitPending = false;
    }

    protected override void OnOrderDenied(OrderDenied e)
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
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        _dailyRealizedPnl += e.RealizedPnl.Amount;
        if (e.RealizedPnl.Amount < 0m && Config.LossCooldownBars > 0)
        {
            _cooldownUntilBar = _barIndex + Config.LossCooldownBars;
        }

        ResetPositionTracking();
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            CloseAllPositions(Config.MarketKey);
        }
    }

    private void ManageOpenLong(Bar bar, Position position, decimal efficiencyRatio)
    {
        if (_exitPending)
        {
            return;
        }

        _barsInPosition++;
        if (_entryPrice <= 0m)
        {
            _entryPrice = position.AvgPxOpen;
            _peakPrice = Math.Max(position.AvgPxOpen, bar.High.Value);
            _activeStop = _entryPrice - (Config.InitialStopAtrMultiple * _atr.Value);
            _takeProfitPrice = _entryPrice + (Config.TakeProfitAtrMultiple * _atr.Value);
        }

        if (bar.High.Value > _peakPrice)
        {
            _peakPrice = bar.High.Value;
        }

        decimal candidateTrail = _peakPrice - (Config.TrailAtrMultiple * _atr.Value);
        if (candidateTrail > _activeStop)
        {
            _activeStop = candidateTrail;
        }

        string? exitTag = null;
        if (bar.Close.Value <= _activeStop)
        {
            exitTag = "exit:stop";
        }
        else if (bar.Close.Value >= _takeProfitPrice)
        {
            exitTag = "exit:target";
        }
        else if (_barsInPosition >= Config.MinHoldBars
            && bar.Close.Value < _keltner.Middle
            && efficiencyRatio < Config.MinEfficiencyRatio / 2m)
        {
            exitTag = "exit:channel";
        }

        if (exitTag is null)
        {
            return;
        }

        _exitPending = true;
        MarketOrder exitOrder = OrderFactory.Market(
            Config.MarketKey,
            OrderSide.Sell,
            position.Quantity,
            TimeInForce.Gtc,
            reduceOnly: true,
            tags: [exitTag]);
        SubmitOrder(exitOrder);
    }

    private Quantity? ComputePositionSize(decimal closePrice, decimal atr)
    {
        if (_instrument is null || closePrice <= 0m || atr <= 0m)
        {
            return null;
        }

        decimal freeQuote = FreeQuoteBalance();
        if (freeQuote <= 0m)
        {
            return null;
        }

        decimal stopDistance = Config.InitialStopAtrMultiple * atr;
        decimal riskBudget = freeQuote * (Config.RiskPercentPerTrade / 100m);
        decimal maxNotional = freeQuote * (Config.MaxAllocationPercent / 100m);
        decimal riskBasedQty = riskBudget / stopDistance;
        decimal allocationCapQty = maxNotional / closePrice;
        decimal rawQty = Math.Min(riskBasedQty, allocationCapQty);
        if (rawQty <= 0m)
        {
            return null;
        }

        Quantity quantity = _instrument.MakeQuantity(rawQty);
        if (quantity.IsZero)
        {
            return null;
        }

        if (_instrument.MinQuantity is { } minQty && quantity.Value < minQty.Value)
        {
            return null;
        }

        if (_instrument.MinNotional is { } minNotional && quantity.Value * closePrice < minNotional.Amount)
        {
            return null;
        }

        return quantity;
    }

    private decimal? UpdateEfficiencyRatio(decimal close)
    {
        _closeWindow.Enqueue(close);
        while (_closeWindow.Count > Config.EfficiencyPeriod + 1)
        {
            _closeWindow.Dequeue();
        }

        if (_closeWindow.Count < Config.EfficiencyPeriod + 1)
        {
            return null;
        }

        decimal first = 0m;
        decimal previous = 0m;
        decimal pathLength = 0m;
        bool hasFirst = false;
        foreach (decimal sample in _closeWindow)
        {
            if (!hasFirst)
            {
                first = sample;
                previous = sample;
                hasFirst = true;
                continue;
            }

            pathLength += Math.Abs(sample - previous);
            previous = sample;
        }

        if (pathLength == 0m)
        {
            return 0m;
        }

        decimal netChange = Math.Abs(previous - first);
        return netChange / pathLength;
    }

    private void UpdateUtcDayWindow(UnixNanos eventTime)
    {
        DateOnly day = DateOnly.FromDateTime(eventTime.ToDateTimeOffset().UtcDateTime);
        if (_currentUtcDay != day)
        {
            _currentUtcDay = day;
            _dailyRealizedPnl = 0m;
            _dayStartEquity = FreeQuoteBalance();
        }
    }

    private bool IsDailyLossBreached()
    {
        if (_dayStartEquity <= 0m)
        {
            return false;
        }

        decimal lossCap = _dayStartEquity * (Config.DailyLossLimitPercent / 100m);
        return _dailyRealizedPnl <= -lossCap;
    }

    private decimal FreeQuoteBalance()
    {
        if (_instrument is null)
        {
            return 0m;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        return account?.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? 0m;
    }

    private void ResetPositionTracking()
    {
        _entryPending = false;
        _exitPending = false;
        _entryPrice = 0m;
        _peakPrice = 0m;
        _activeStop = 0m;
        _takeProfitPrice = 0m;
        _barsInPosition = 0;
    }
}
