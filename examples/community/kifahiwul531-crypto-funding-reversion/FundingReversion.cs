using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.FundingReversion;

/// <summary>
/// Fade one retest of a stretched hourly close per extreme eight-hour settlement.
/// The venue owns the linked exits, including during the entry bar.
/// </summary>
public sealed class FundingReversion : Strategy<FundingReversionConfig>
{
    private const long _hour = UnixNanos.NanosPerHour;
    private const long _interval = 8 * _hour;
    private readonly FundingWindow _history;
    private readonly ExponentialMovingAverage _ema;
    private readonly AverageTrueRange _atr;
    private readonly RelativeStrengthIndex _rsi;
    private readonly AverageDirectionalIndex _adx;
    private CryptoPerpetual? _instrument;
    private UnixNanos? _slot;
    private UnixNanos? _lastBar;
    private decimal _rate;
    private decimal? _score;
    private bool _attempted;
    private Order? _entry;
    private Order? _stop;
    private decimal _entryAtr;
    private decimal _entryBalance;
    private UnixNanos? _closedAt;
    private UnixNanos? _lossAt;
    private decimal _peak;
    private bool _halted;

    public FundingReversion(FundingReversionConfig config)
        : base(config)
    {
        config.Validate();
        _history = new FundingWindow(config.FundingWindow);
        _ema = new ExponentialMovingAverage(config.EmaPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _rsi = new RelativeStrengthIndex(config.RsiPeriod);
        _adx = new AverageDirectionalIndex(config.AdxPeriod);
    }

    protected override void OnStart()
    {
        if (Cache.Instrument(Config.MarketKey) is not CryptoPerpetual contract || contract.IsInverse ||
            contract.QuoteCurrency != Currencies.USDT || contract.SettlementCurrency != Currencies.USDT ||
            contract.Multiplier.Value <= 0m || Portfolio.Account(contract.Venue) is not MarginAccount)
        {
            Log.LogError("Expected a linear USDT perpetual on a margin account for {MarketKey}.", Config.MarketKey);
            return;
        }

        _instrument = contract;
        RegisterIndicatorForBars(Config.CandleSeries, _ema);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _rsi);
        RegisterIndicatorForBars(Config.CandleSeries, _adx);
        SubscribeFundingRates(Config.MarketKey);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (_instrument is null || update.MarketKey != Config.MarketKey || update.EventTime > Clock.Timestamp)
        {
            return;
        }

        UnixNanos slot = update.EventTime.FloorTo(_interval);
        if (slot <= _slot || update.EventTime.Value - slot.Value >= _hour)
        {
            return;
        }

        if (_slot is { } previous && slot.Value - previous.Value != _interval)
        {
            _history.Reset();
        }

        _slot = slot;
        _rate = update.Rate;
        _score = _history.Update(_rate);
        _attempted = false;
        CancelEntry();

        // The margin venue has already settled this payment and updated cash.
        if (CheckEquity() is null || OpenPosition() is not { } position)
        {
            return;
        }

        int crowd = position.IsLong ? -1 : 1;
        if (_score is null || crowd * _score.Value <= Config.ExitZ || crowd * _rate <= 0m)
        {
            Flatten("funding-normalized");
        }
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || bar.IsRevision || bar.CandleSeries != Config.CandleSeries ||
            bar.EventTime <= _lastBar || bar.EventTime > Clock.Timestamp)
        {
            return;
        }

        _lastBar = bar.EventTime;
        // Resting orders have already seen this bar's path. An unfilled retest gets no second bar.
        CancelEntry();
        if (CheckEquity() is not { } equity)
        {
            return;
        }

        if (_slot is not { } slot || slot != bar.EventTime.FloorTo(_interval))
        {
            Flatten("stale-funding");
            return;
        }

        if (OpenPosition() is { } position)
        {
            Manage(position, bar);
            return;
        }

        // Leave a full bar to fill before the next scheduled funding boundary.
        if (_attempted || !Portfolio.IsFlat(Config.MarketKey) ||
            (_lossAt is { } loss && (bar.EventTime.Value - loss.Value) / _hour < Config.CooldownHours) ||
            bar.EventTime.Value - slot.Value >= _interval - _hour)
        {
            return;
        }

        decimal close = bar.Close.Value;
        if (Signal(close) is { } side &&
            TradePlan.Create(Config, _instrument, side, equity, close, _ema.Value, _atr.Value) is { } plan)
        {
            SubmitRetest(plan, equity);
        }
    }

    private OrderSide? Signal(decimal close)
    {
        if (!IndicatorsInitialized || _score is not { } z || _atr.Value <= 0m || _adx.Value > Config.MaxAdx)
        {
            return null;
        }

        decimal stretch = (close - _ema.Value) / _atr.Value;
        if (_rate >= Config.MinAbsRate && z >= Config.EntryZ && stretch >= Config.StretchAtr && _rsi.Value >= Config.RsiExtreme)
        {
            return OrderSide.Sell;
        }

        if (_rate <= -Config.MinAbsRate && z <= -Config.EntryZ && stretch <= -Config.StretchAtr && _rsi.Value <= 100m - Config.RsiExtreme)
        {
            return OrderSide.Buy;
        }

        return null;
    }

    private void SubmitRetest(TradePlan plan, decimal equity)
    {
        OrderList bracket = OrderFactory.BracketOrder(Config.MarketKey, plan.Side, plan.Size, plan.Stop, plan.Target,
            entryPrice: plan.Entry, entryType: OrderType.Limit, entryPostOnly: true,
            entryTags: ["carry-retest"], stopLossTags: ["exit:atr-stop"], takeProfitTags: ["exit:ema"]);
        _attempted = true;
        _entryBalance = equity;
        _entryAtr = _atr.Value;
        _entry = bracket.First;
        _entry.SetSizingReferencePrice(plan.Entry.Value);
        _stop = bracket.Orders.Single(order => order.Type == OrderType.StopMarket);
        SubmitOrderList(bracket);
    }

    private Position? OpenPosition() =>
        Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId).SingleOrDefault();

    private decimal? CheckEquity()
    {
        if (Portfolio.Account(Config.MarketKey.Venue)?.BalanceTotal(Currencies.USDT) is not { } cash ||
            Portfolio.UnrealizedPnl(Config.MarketKey) is not { } open)
        {
            Flatten("missing-equity");
            return null;
        }

        // A fill callback precedes the venue's balance publication. Reconcile on the next
        // data callback so the loss test sees both commissions and every funding payment.
        if (_closedAt is { } closed)
        {
            if (cash.Amount < _entryBalance)
            {
                _lossAt = closed;
            }

            _closedAt = null;
        }

        decimal equity = cash.Amount + open.Amount;
        _peak = Math.Max(_peak, equity);
        if (_halted || equity <= 0m || _peak - equity >= _peak * Config.MaxDrawdown)
        {
            _halted = true;
            Flatten("drawdown");
            return null;
        }

        return equity;
    }

    private void Manage(Position position, Bar bar)
    {
        if ((bar.EventTime.Value - position.TsOpened.Value) / _hour >= Config.MaxHoldHours)
        {
            Flatten("time");
            return;
        }

        if (_stop is not { IsOpen: true, TriggerPrice: { } current })
        {
            Flatten("missing-stop");
            return;
        }

        if (!_stop.IsPending && TradePlan.Tighten(Config, position.Instrument, position.IsLong,
            position.AvgPxOpen, _entryAtr, bar.Close.Value, current.Value) is { } next)
        {
            ModifyOrder(_stop, triggerPrice: next);
        }
    }

    private void CancelEntry()
    {
        if (_entry is { IsOpen: true, IsPending: false })
        {
            CancelOrder(_entry);
        }
    }

    // Cancel a partially filled remainder so the venue releases the bracket for the actual fill.
    protected override void OnPositionOpened(PositionOpened e) => CancelEntry();

    protected override void OnPositionClosed(PositionClosed e)
    {
        _closedAt = e.EventTime;
        _entry = _stop = null;
    }

    private void Flatten(string reason)
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey, tags: [$"exit:{reason}"]);
    }

    protected override void OnStop()
    {
        if (_instrument is not null)
        {
            UnsubscribeBars(Config.CandleSeries);
            UnsubscribeFundingRates(Config.MarketKey);
            CancelAllOrders(Config.MarketKey);
            CloseAllPositions(Config.MarketKey, tags: ["SHUTDOWN"]);
        }

        ClearState();
    }

    protected override void OnReset()
    {
        base.OnReset();
        ClearState();
    }

    private void ClearState()
    {
        _history.Reset();
        _ema.Reset();
        _atr.Reset();
        _rsi.Reset();
        _adx.Reset();
        _instrument = null;
        _slot = _lastBar = _closedAt = _lossAt = null;
        _entry = _stop = null;
        _score = null;
        _rate = _entryAtr = _entryBalance = _peak = 0m;
        _attempted = _halted = false;
    }
}
