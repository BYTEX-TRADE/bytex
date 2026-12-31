using System.Buffers.Binary;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace NGAmar.TurnOfMonth;

public sealed record TurnOfMonthConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Days the window is moved from the month end. 0 is the strategy; anything else is a placebo.</summary>
    public int WindowShiftDays { get; init; }

    /// <summary>Calendar days held: the last day of the month and the first three of the next.</summary>
    public int HoldDays { get; init; } = 4;

    /// <summary>How late after the window opens an entry is still allowed, for a missing candle.</summary>
    public int EntryGraceHours { get; init; } = 8;

    /// <summary>ATR length in bars for the stop and the size (84 four-hour bars = 14 days).</summary>
    public int AtrPeriod { get; init; } = 84;

    /// <summary>ATR length in bars for normal volatility (540 four-hour bars = 90 days).</summary>
    public int BaselineAtrPeriod { get; init; } = 540;

    /// <summary>No entry while ATR is above this multiple of its baseline.</summary>
    public decimal MaxVolatilityRatio { get; init; } = 1.5m;

    public decimal StopAtrMultiple { get; init; } = 5m;

    /// <summary>Share of the free quote balance lost if the stop fills at its trigger, before costs.</summary>
    public decimal RiskPerTrade { get; init; } = 0.01m;

    /// <summary>Most of the free quote balance one position may use.</summary>
    public decimal MaxPositionShare { get; init; } = 0.4m;
}

/// <summary>
/// Long only. Buys once at the turn of the month, sizes the position from volatility, protects every fill with a
/// stop, and is flat again on a fixed date. Sits a month out when volatility is far above normal.
/// </summary>
public sealed class TurnOfMonth : Strategy<TurnOfMonthConfig>
{
    private const string LastWindowKey = "last-window";

    private readonly AverageTrueRange _atr;
    private readonly AverageTrueRange _baseline;
    private Instrument? _instrument;
    private DateTime _lastWindow = DateTime.MinValue;
    private decimal _stopDistance;

    public TurnOfMonth(TurnOfMonthConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.HoldDays, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.HoldDays, 20);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.EntryGraceHours, 0);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.StopAtrMultiple);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.RiskPerTrade);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.MaxPositionShare);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.MaxPositionShare, 1m);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _baseline = new AverageTrueRange(config.BaselineAtrPeriod);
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
        RegisterIndicatorForBars(Config.CandleSeries, _baseline);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        // Bars are stamped at their close, so this is the moment the decision is made.
        DateTime now = bar.EventTime.ToDateTimeOffset().UtcDateTime;
        (DateTime Start, DateTime End)? window = MonthWindow.Containing(now, Config.WindowShiftDays, Config.HoldDays);

        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            if (window is null || window.Value.Start != _lastWindow)
            {
                CancelAllOrders(Config.MarketKey);
                CloseAllPositions(Config.MarketKey);
            }

            return;
        }

        if (window is not { } open || open.Start == _lastWindow || now > open.Start.AddHours(Config.EntryGraceHours) || !IndicatorsInitialized)
        {
            return;
        }

        // One decision per window: a stopped or skipped month is not tried again.
        _lastWindow = open.Start;
        decimal ratio = _atr.Value / _baseline.Value;
        if (ratio > Config.MaxVolatilityRatio)
        {
            Log.LogInformation("Skipped {Window:yyyy-MM-dd}: volatility is {Ratio:F2} times normal", open.Start, ratio);
            return;
        }

        Enter(bar.Close.Value);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (!e.IsBuy || _instrument is null)
        {
            return;
        }

        // Each fill gets a stop of its own size, so a partly filled entry is never unprotected.
        Price trigger = _instrument.MakePrice(e.LastPx.Value - _stopDistance);
        SubmitOrder(OrderFactory.StopMarket(Config.MarketKey, OrderSide.Sell, e.LastQty, trigger, reduceOnly: true));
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

    protected override IDictionary<string, byte[]> OnSave()
    {
        byte[] ticks = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(ticks, _lastWindow.Ticks);
        return new Dictionary<string, byte[]> { [LastWindowKey] = ticks };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (state.TryGetValue(LastWindowKey, out byte[]? ticks))
        {
            _lastWindow = new DateTime(BinaryPrimitives.ReadInt64LittleEndian(ticks), DateTimeKind.Utc);
        }
    }

    private void Enter(decimal price)
    {
        decimal equity = Portfolio.Account(Config.MarketKey.Venue)?.BalanceFree(_instrument!.QuoteCurrency)?.Amount ?? 0m;
        _stopDistance = _atr.Value * Config.StopAtrMultiple;
        if (equity <= 0m || _stopDistance <= 0m || _stopDistance >= price)
        {
            return;
        }

        decimal size = Math.Min(equity * Config.RiskPerTrade / _stopDistance, equity * Config.MaxPositionShare / price);
        Quantity quantity = _instrument!.MakeQuantity(size);
        if (quantity.Value > 0m)
        {
            SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, quantity));
        }
    }
}

/// <summary>Makes the assembly discoverable; the strategy is referenced by type name.</summary>
public sealed class TurnOfMonthPlugin : IPlugin
{
    public string Id => "n-g-amar.turn-of-month";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
