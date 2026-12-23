using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace EarlyLow;

public sealed record EarlyLowConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    /// <summary>One-hour candles stamped with their close.</summary>
    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Hours after Monday 00:00 UTC at which the week is judged. 72 is Thursday 00:00.</summary>
    public int DecisionHour { get; init; } = 72;

    /// <summary>The low has to have been set within this many hours of Monday 00:00 UTC. 24 is Monday.</summary>
    public int EarlyHours { get; init; } = 24;

    /// <summary>Share of the account lost if the stop fills at its trigger, before costs.</summary>
    public decimal RiskFraction { get; init; } = 0.01m;

    /// <summary>The most of the account one entry may spend. Below one, so that fees and slippage fit.</summary>
    public decimal MaxNotionalFraction { get; init; } = 0.98m;

    /// <summary>
    /// False enters every week with the same stop, size and exit. It is the control the rule is measured against.
    /// </summary>
    public bool RequireSignal { get; init; } = true;
}

/// <summary>
/// Buys on Thursday 00:00 UTC when the week's low was set on Monday and price stands in the upper half of the week's
/// range. The stop is that low. Whatever is left is sold when the week ends.
/// </summary>
public sealed class EarlyLowStrategy : Strategy<EarlyLowConfig>
{
    private const int HoursPerWeek = 7 * 24;

    /// <summary>1970-01-05, the first Monday of the Unix epoch.</summary>
    private const long FirstMondayNanos = 4L * UnixNanos.NanosPerDay;

    private Instrument? _instrument;
    private ClientOrderId? _entryId;
    private long _week = long.MinValue;
    private bool _weekIsWhole;
    private decimal _high;
    private decimal _low;
    private decimal _earlyLow;
    private decimal _stopPrice;

    public EarlyLowStrategy(EarlyLowConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.EarlyHours, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.DecisionHour, config.EarlyHours);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(config.DecisionHour, HoursPerWeek);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.RiskFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MaxNotionalFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.MaxNotionalFraction, 1m);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        // A candle belongs to the week it opened in: the one stamped Monday 00:00 is Sunday's last hour.
        long sinceMonday = bar.EventTime.Value - FirstMondayNanos - UnixNanos.NanosPerHour;
        long week = Math.DivRem(sinceMonday, HoursPerWeek * UnixNanos.NanosPerHour, out long intoWeek);
        int closeHour = (int)(intoWeek / UnixNanos.NanosPerHour) + 1;

        if (week != _week)
        {
            // Sunday's last candle can be missing from an archive. The week is over all the same.
            Exit();
            _week = week;
            _weekIsWhole = closeHour == 1;
            _high = bar.High.Value;
            _low = bar.Low.Value;
            _earlyLow = bar.Low.Value;
        }
        else
        {
            _high = Math.Max(_high, bar.High.Value);
            _low = Math.Min(_low, bar.Low.Value);
            if (closeHour <= Config.EarlyHours)
            {
                _earlyLow = _low;
            }
        }

        if (closeHour == Config.DecisionHour)
        {
            Decide(bar.Close.Value);
        }
        else if (closeHour == HoursPerWeek)
        {
            Exit();
        }
    }

    private void Decide(decimal close)
    {
        // A week joined part-way through has a low nobody saw.
        if (_instrument is null || !_weekIsWhole || !Portfolio.IsFlat(Config.MarketKey))
        {
            return;
        }

        bool earlyLowHolds = _low == _earlyLow;
        bool upperHalf = close > (_high + _low) / 2m;
        if (Config.RequireSignal && !(earlyLowHolds && upperHalf))
        {
            return;
        }

        decimal risk = close - _low;
        if (risk <= 0m || Portfolio.Account(Config.MarketKey.Venue)?.BalanceTotal(_instrument.QuoteCurrency) is not { } cash)
        {
            return;
        }

        decimal byRisk = cash.Amount * Config.RiskFraction / risk;
        decimal byCash = cash.Amount * Config.MaxNotionalFraction / close;
        Quantity quantity = _instrument.MakeQuantity(Math.Min(byRisk, byCash));
        if (quantity.Value <= 0m)
        {
            return;
        }

        _stopPrice = _low;
        MarketOrder entry = OrderFactory.Market(Config.MarketKey, OrderSide.Buy, quantity);
        _entryId = entry.ClientOrderId;
        SubmitOrder(entry);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        // Each piece of the entry is protected as it arrives, so a partial fill is never without a stop.
        if (e.ClientOrderId == _entryId && _instrument is not null)
        {
            SubmitOrder(OrderFactory.StopMarket(Config.MarketKey, OrderSide.Sell, e.LastQty, _instrument.MakePrice(_stopPrice), reduceOnly: true));
        }
    }

    protected override void OnStop() => Exit();

    private void Exit()
    {
        if (_instrument is null || Portfolio.IsFlat(Config.MarketKey))
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }
}

public sealed class EarlyLowPlugin : IPlugin
{
    public string Id => "community.early-low";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
