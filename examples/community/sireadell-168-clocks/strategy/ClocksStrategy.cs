using System.Text;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Sireadell.Clocks168;

/// <summary>
/// One weekly trend rule run 168 times side by side, once for every hour of the week at which it could be checked. The
/// holding is the share of those 168 that say yes, so no hour is picked and no single hour can decide the result.
/// </summary>
/// <remarks>
/// One decision per hourly close. A rebalance is a market-to-limit order for the next candle's open, sent only when the
/// holding is more than <see cref="ClocksConfig.Band"/> of equity away from its target. A resting stop sits under the
/// best close of the last week of the holding; when it is hit every clock says no until its own hour comes round again.
/// </remarks>
public sealed class ClocksStrategy : Strategy<ClocksConfig>
{
    private const string StateKey = "clocks";
    private const long Hour = 3_600_000_000_000L;

    private readonly ClockRule _rule;
    private Instrument? _instrument;
    private Currency? _coin;
    private Order? _rebalance;
    private Order? _stop;

    public ClocksStrategy(ClocksConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.MaxExposure is <= 0m or > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.MaxExposure, "A cash account can hold between 0 and 100 % of equity in the coin.");
        }

        if (config.Band is < 0m or >= 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.Band, "The band is a share of equity between 0 and 1.");
        }

        (int teams, int team) = config.Mode switch
        {
            ClockMode.Single => (ClockRule.Clocks, config.Clock),
            ClockMode.Team => (config.Teams, config.Clock),
            _ => (1, 0),
        };
        _rule = new ClockRule(config.Weeks, teams, team, config.StopFraction);
    }

    /// <summary>How many of the clocks that count said yes as of the last close, for tests and logs.</summary>
    public int Votes => _rule.Votes;

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        if (_instrument.BaseCurrency is null)
        {
            Log.LogError("{MarketKey} has no base currency; this strategy holds a spot coin against cash.", Config.MarketKey);
            _instrument = null;
            return;
        }

        if (!Config.CandleSeries.Spec.IsTimeAggregated || Config.CandleSeries.Spec.IntervalNanos != Hour)
        {
            Log.LogError("{CandleSeries} is not a one hour series; a clock is an hour of the week.", Config.CandleSeries);
            _instrument = null;
            return;
        }

        _coin = _instrument.BaseCurrency;
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || _coin is null || Portfolio.Account(Config.MarketKey.Venue) is not { } account)
        {
            return;
        }

        decimal price = bar.Close.Value;
        decimal cash = account.BalanceTotal(_instrument.QuoteCurrency)?.Amount ?? 0m;
        decimal coin = account.BalanceTotal(_coin)?.Amount ?? 0m;
        decimal equity = cash + (coin * price);

        // The candle's own stamp is the clock. The machine's time is never read.
        bool holding = Tradable(coin) is not null;
        if (!_rule.Update(bar.EventTime.Value / Hour, price, holding) || equity <= 0m)
        {
            return;
        }

        // A close at or under the stop level with coin still held (what a gap or a thin candle left behind) is a stop hit.
        bool stops = Config.Mode != ClockMode.Hold;
        if (stops && holding && _rule.StopLevel >= price)
        {
            _rule.StopHit();
        }

        if (_rebalance is { IsClosed: false })
        {
            return;
        }

        _rebalance = null;
        decimal held = coin * price;
        decimal weight = stops ? _rule.Weight : 1m;
        decimal target = weight * Config.MaxExposure * equity;
        decimal gap = target - held;
        bool due = Math.Abs(gap) >= Config.Band * equity || (target == 0m && held > 0m);
        Quantity? size = due ? Tradable(gap > 0m ? gap / price : Math.Min(-gap / price, coin)) : null;
        bool selling = gap < 0m && size is not null;

        // The stop reserves the coin it would sell, so it is cut to what will be left before a sale is sent. The coin
        // that stays is never without its stop.
        if (stops)
        {
            KeepStop(selling ? coin - size!.Value.Value : coin, price);
        }

        if (size is { } quantity)
        {
            _rebalance = OrderFactory.MarketToLimit(
                Config.MarketKey, selling ? OrderSide.Sell : OrderSide.Buy, quantity, TimeInForce.AtTheOpen, tags: ["rebalance"]);
            SubmitOrder(_rebalance);
        }
    }

    /// <summary>An amount of coin as an order size, or null when the venue would not take it.</summary>
    private Quantity? Tradable(decimal amount)
    {
        if (amount <= 0m)
        {
            return null;
        }

        Quantity quantity = _instrument!.MakeQuantity(amount);
        bool tooSmall = quantity.Value <= 0m || (_instrument.MinQuantity is { } min && quantity.Value < min.Value);
        return tooSmall ? null : quantity;
    }

    /// <summary>Keeps one sell stop for <paramref name="coin"/> under the best close, or none when there is nothing to protect.</summary>
    private void KeepStop(decimal coin, decimal price)
    {
        if (_stop is { IsClosed: true })
        {
            _stop = null;
        }

        Price trigger = _instrument!.MakePrice(_rule.StopLevel);
        if (Tradable(coin) is not { } quantity || trigger.Value <= 0m || trigger.Value >= price)
        {
            if (_stop is { IsPending: false } idle)
            {
                CancelOrder(idle);
            }

            return;
        }

        if (_stop is null)
        {
            _stop = OrderFactory.StopMarket(Config.MarketKey, OrderSide.Sell, quantity, trigger, tags: ["stop"]);
            SubmitOrder(_stop);
            return;
        }

        if (_stop.IsInflight)
        {
            return;
        }

        // A stop that has already begun to fill is selling: it is taken off, and the next close decides what is left.
        if (_stop.FilledQuantity.Value > 0m)
        {
            CancelOrder(_stop);
            return;
        }

        // Move it only when it is worth a message: a different size, or a trigger more than 0.1 % away.
        decimal current = _stop.TriggerPrice?.Value ?? 0m;
        if (_stop.Quantity.Value != quantity.Value || Math.Abs(current - trigger.Value) > trigger.Value * 0.001m)
        {
            ModifyOrder(_stop, quantity, triggerPrice: trigger);
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (_stop is not null && e.ClientOrderId == _stop.ClientOrderId)
        {
            Log.LogInformation("Stop filled {Qty} @ {Px}: every clock says no until its own hour comes round.", e.LastQty, e.LastPx);
            _rule.StopHit();
        }
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
    }

    protected override IDictionary<string, byte[]> OnSave() =>
        new Dictionary<string, byte[]>(StringComparer.Ordinal) { [StateKey] = Encoding.UTF8.GetBytes(_rule.Snapshot()) };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.TryGetValue(StateKey, out byte[]? bytes))
        {
            _rule.Restore(Encoding.UTF8.GetString(bytes));
        }
    }
}
