using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Community.ShadowFirst;

public sealed record ShadowFirstConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int EntryPeriod { get; init; } = 24;

    public int ExitPeriod { get; init; } = 12;

    public int AtrPeriod { get; init; } = 14;

    public decimal StopAtrMultiple { get; init; } = 2m;

    /// <summary>Paper losses in a row required before a real entry. Zero trades every signal (the unfiltered base).</summary>
    public int ShadowLosses { get; init; } = 3;

    /// <summary>Share of the free quote balance lost if the stop fills at its trigger, fees not included.</summary>
    public decimal RiskFraction { get; init; } = 0.01m;

    public decimal MaxBalanceFraction { get; init; } = 0.95m;
}

/// <summary>
/// Long-only channel breakout that keeps a paper trade for every signal and sends a real order only after the paper
/// trades have lost <see cref="ShadowFirstConfig.ShadowLosses"/> times in a row.
/// </summary>
public sealed class ShadowFirst : Strategy<ShadowFirstConfig>
{
    private readonly DonchianChannel _entryChannel;
    private readonly DonchianChannel _exitChannel;
    private readonly AverageTrueRange _atr;
    private Instrument? _instrument;

    // The paper trade. Entry is zero while there is none.
    private decimal _paperEntry;
    private decimal _paperStop;
    private int _lossStreak;

    private ClientOrderId? _realEntry;

    public ShadowFirst(ShadowFirstConfig config)
        : base(config)
    {
        _entryChannel = new DonchianChannel(config.EntryPeriod, excludeCurrent: true);
        _exitChannel = new DonchianChannel(config.ExitPeriod, excludeCurrent: true);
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

        RegisterIndicatorForBars(Config.CandleSeries, _entryChannel);
        RegisterIndicatorForBars(Config.CandleSeries, _exitChannel);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (!_entryChannel.IsInitialized || !_exitChannel.IsInitialized || !_atr.IsInitialized || _instrument is null)
        {
            return;
        }

        decimal close = bar.Close.Value;
        if (_paperEntry > 0m)
        {
            // The same prices the simulated venue uses: a stop fills at its trigger, or at the open after a gap,
            // and a market order on a closed candle fills halfway from the close to the candle's adverse extreme.
            if (bar.Low.Value <= _paperStop)
            {
                ClosePaper(Math.Min(_paperStop, bar.Open.Value));
            }
            else if (close < _exitChannel.Lower)
            {
                ClosePaper(_instrument.MakePrice(close + (bar.Low.Value - close) / 2m).Value);
            }
        }

        if (_paperEntry == 0m && close > _entryChannel.Upper)
        {
            OpenPaper(bar);
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        // The stop goes to the venue once the entry is filled in full.
        if (_realEntry != e.ClientOrderId || Cache.Order(e.ClientOrderId) is not { IsClosed: true } entry)
        {
            return;
        }

        _realEntry = null;
        SubmitOrder(OrderFactory.StopMarket(Config.MarketKey, OrderSide.Sell, entry.FilledQuantity, _instrument!.MakePrice(_paperStop), reduceOnly: true));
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

    private void OpenPaper(Bar bar)
    {
        decimal close = bar.Close.Value;
        decimal entry = _instrument!.MakePrice(close + (bar.High.Value - close) / 2m).Value;
        decimal stop = _instrument.MakePrice(entry - Config.StopAtrMultiple * _atr.Value).Value;
        if (stop <= 0m || stop >= close)
        {
            return;
        }

        _paperEntry = entry;
        _paperStop = stop;
        if (_lossStreak >= Config.ShadowLosses && Portfolio.IsFlat(Config.MarketKey))
        {
            BuyReal();
        }
    }

    private void ClosePaper(decimal exit)
    {
        decimal fee = _instrument!.TakerFee;
        decimal net = exit * (1m - fee) - _paperEntry * (1m + fee);
        _lossStreak = net < 0m ? _lossStreak + 1 : 0;
        Log.LogInformation("Paper trade closed: {Entry} -> {Exit}, losses in a row {Streak}",
            _paperEntry.ToString(CultureInfo.InvariantCulture), exit.ToString(CultureInfo.InvariantCulture), _lossStreak);
        _paperEntry = 0m;

        // The real trade, when there is one, leaves with the paper trade. Its stop may already have done that.
        CancelAllOrders(Config.MarketKey);
        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            CloseAllPositions(Config.MarketKey);
        }
    }

    private void BuyReal()
    {
        decimal free = Cache.AccountForVenue(Config.MarketKey.Venue)?.BalanceFree(_instrument!.QuoteCurrency)?.Amount ?? 0m;
        decimal size = Math.Min(
            free * Config.RiskFraction / (_paperEntry - _paperStop),
            free * Config.MaxBalanceFraction / _paperEntry);
        if (size < (_instrument!.MinQuantity?.Value ?? 0m) || size <= 0m)
        {
            return;
        }

        MarketOrder order = OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(size));
        _realEntry = order.ClientOrderId;
        SubmitOrder(order);
    }
}
