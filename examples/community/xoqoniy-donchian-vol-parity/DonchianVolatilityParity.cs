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

namespace Xoqoniy.Strategies;

public sealed record DonchianVolatilityParityConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int EntryChannelPeriod { get; init; } = 55;

    public int ExitChannelPeriod { get; init; } = 20;

    public int TrendEmaPeriod { get; init; } = 100;

    public int ObvSmaPeriod { get; init; } = 20;

    public int AtrPeriod { get; init; } = 14;

    public decimal InitialStopAtr { get; init; } = 2.0m;

    public decimal TrailStopAtr { get; init; } = 3.0m;

    public decimal RiskPerTradePct { get; init; } = 1.0m;

    public decimal MaxBalancePct { get; init; } = 30.0m;

    public decimal MaxDrawdownPct { get; init; } = 12.0m;

    public int LossCooldownBars { get; init; } = 6;
}

/// <summary>
/// Long-only Donchian breakout with macro EMA trend filter, OBV accumulation confirmation,
/// inverse-volatility ATR position sizing, Chandelier trailing stop, and drawdown circuit breaker.
/// </summary>
public sealed class DonchianVolatilityParity : Strategy<DonchianVolatilityParityConfig>
{
    private readonly DonchianChannel _entryChannel;
    private readonly DonchianChannel _exitChannel;
    private readonly ExponentialMovingAverage _trendEma;
    private readonly OnBalanceVolume _obv;
    private readonly SimpleMovingAverage _obvSma;
    private readonly AverageTrueRange _atr;

    private Instrument? _instrument;
    private decimal _previousTrendEma;
    private bool _hasPreviousTrendEma;
    private decimal _peakQuoteBalance;
    private decimal _entryPrice;
    private decimal _initialStop;
    private decimal _highestSinceEntry;
    private bool _exitSubmitted;
    private int _cooldownLeft;

    public DonchianVolatilityParity(DonchianVolatilityParityConfig config)
        : base(config)
    {
        _entryChannel = new DonchianChannel(config.EntryChannelPeriod, excludeCurrent: true);
        _exitChannel = new DonchianChannel(config.ExitChannelPeriod, excludeCurrent: true);
        _trendEma = new ExponentialMovingAverage(config.TrendEmaPeriod);
        _obv = new OnBalanceVolume();
        _obvSma = new SimpleMovingAverage(config.ObvSmaPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. Strategy will stay idle.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _entryChannel);
        RegisterIndicatorForBars(Config.CandleSeries, _exitChannel);
        RegisterIndicatorForBars(Config.CandleSeries, _trendEma);
        RegisterIndicatorForBars(Config.CandleSeries, _obv);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        if (_obv.IsInitialized)
        {
            _obvSma.UpdateRaw(_obv.Value);
        }

        decimal prevTrend = _previousTrendEma;
        bool hasPrevTrend = _hasPreviousTrendEma;
        if (_trendEma.IsInitialized)
        {
            _previousTrendEma = _trendEma.Value;
            _hasPreviousTrendEma = true;
        }

        if (_cooldownLeft > 0)
        {
            _cooldownLeft--;
        }

        if (!_entryChannel.IsInitialized || !_exitChannel.IsInitialized || !_trendEma.IsInitialized || !_obvSma.IsInitialized || !_atr.IsInitialized || !hasPrevTrend)
        {
            return;
        }

        decimal close = bar.Close.Value;
        decimal high = bar.High.Value;
        decimal atr = _atr.Value;
        if (atr <= 0m)
        {
            return;
        }

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            ManageOpenLong(bar, close, high, atr);
            return;
        }

        _exitSubmitted = false;

        if (!Portfolio.IsFlat(Config.MarketKey) || _cooldownLeft > 0)
        {
            return;
        }

        decimal freeQuote = ReadFreeQuoteBalance();
        if (freeQuote > _peakQuoteBalance)
        {
            _peakQuoteBalance = freeQuote;
        }

        if (_peakQuoteBalance > 0m)
        {
            decimal drawdownPct = (_peakQuoteBalance - freeQuote) / _peakQuoteBalance * 100m;
            if (drawdownPct >= Config.MaxDrawdownPct)
            {
                return;
            }
        }

        bool breakout = close > _entryChannel.Upper;
        bool trendAligned = close > _trendEma.Value && _trendEma.Value > prevTrend;
        bool volumeConfirm = _obv.Value > _obvSma.Value;

        if (!breakout || !trendAligned || !volumeConfirm)
        {
            return;
        }

        decimal stopDistance = atr * Config.InitialStopAtr;
        if (stopDistance <= 0m || freeQuote <= 0m)
        {
            return;
        }

        decimal riskBudget = freeQuote * (Config.RiskPerTradePct / 100m);
        decimal riskBasedQty = riskBudget / stopDistance;
        decimal maxNotional = freeQuote * (Config.MaxBalancePct / 100m);
        decimal cappedQty = Math.Min(riskBasedQty, maxNotional / close);

        decimal step = _instrument.SizeIncrement.Value;
        if (step > 0m)
        {
            cappedQty = Math.Floor(cappedQty / step) * step;
        }

        if (cappedQty <= 0m || (_instrument.MinQuantity is { } minQty && cappedQty < minQty.Value))
        {
            return;
        }

        Quantity orderQty = _instrument.MakeQuantity(cappedQty);
        _entryPrice = close;
        _initialStop = close - stopDistance;
        _highestSinceEntry = high;
        SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, orderQty));
    }

    private void ManageOpenLong(Bar bar, decimal close, decimal high, decimal atr)
    {
        if (_exitSubmitted)
        {
            return;
        }

        if (high > _highestSinceEntry)
        {
            _highestSinceEntry = high;
        }

        decimal chandelierStop = _highestSinceEntry - atr * Config.TrailStopAtr;
        decimal activeStop = Math.Max(_initialStop, chandelierStop);

        if (close <= activeStop || close < _exitChannel.Lower)
        {
            _exitSubmitted = true;
            CloseAllPositions(Config.MarketKey);
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.OrderSide == OrderSide.Buy)
        {
            _entryPrice = e.LastPx.Value;
            if (_atr.IsInitialized && _atr.Value > 0m)
            {
                _initialStop = _entryPrice - _atr.Value * Config.InitialStopAtr;
            }

            if (_entryPrice > _highestSinceEntry)
            {
                _highestSinceEntry = _entryPrice;
            }
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        _exitSubmitted = false;
        if (e.RealizedPnl.Amount < 0m)
        {
            _cooldownLeft = Config.LossCooldownBars;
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
    }

    private decimal ReadFreeQuoteBalance()
    {
        if (_instrument is null)
        {
            return 0m;
        }

        Account? account = Cache.AccountForVenue(_instrument.Venue);
        return account?.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? 0m;
    }
}
