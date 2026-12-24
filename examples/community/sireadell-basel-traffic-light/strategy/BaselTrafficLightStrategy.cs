using System.Globalization;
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

namespace Sireadell.BaselTrafficLight;

/// <summary>
/// Runs a small spot account under the rule bank supervisors wrote for trading desks: forecast the coin's bad day,
/// count how often the forecast was too small, and hold the largest position whose capital charge the account covers.
/// When the forecast has been wrong too often the charge goes up, whatever the forecast now says.
/// </summary>
/// <remarks>
/// One decision per daily close. A rebalance is a market-to-limit order for the next candle's open. While the coin is
/// held one stop rests under the whole holding, from the moment of the fill that bought it, and is set again at every
/// close. After a stop nothing is held until <see cref="BaselTrafficLightConfig.CoolOffDays"/> further closes have passed.
/// </remarks>
public sealed class BaselTrafficLightStrategy : Strategy<BaselTrafficLightConfig>
{
    private const string StateKey = "traffic-light";

    private readonly TrafficLight _light;
    private Instrument? _instrument;
    private Currency? _coin;
    private Order? _rebalance;
    private Order? _stop;
    private decimal _held;
    private decimal _stopPrice;
    private int _coolOff;
    private bool _bought;

    public BaselTrafficLightStrategy(BaselTrafficLightConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.RebalanceBand is < 0m or >= 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.RebalanceBand, "The rebalance band is a share of equity between 0 and 1.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(config.CoolOffDays, nameof(config));
        _light = new TrafficLight(config);
    }

    /// <summary>What the last daily close said, for tests and logs.</summary>
    public Reading? Last { get; private set; }

    private bool UsesStop => Config.Rule is HoldingRule.Graded or HoldingRule.Ungraded or HoldingRule.Volatility;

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
        Reading reading = _light.Add(price);
        Last = reading;
        if (_coolOff > 0)
        {
            _coolOff--;
        }

        if (reading.Weight is not { } weight || reading.Forecast is not { } forecast)
        {
            return;
        }

        decimal cash = account.BalanceTotal(_instrument.QuoteCurrency)?.Amount ?? 0m;
        decimal coin = account.BalanceTotal(_coin)?.Amount ?? 0m;
        decimal equity = cash + (coin * price);
        if (equity <= 0m)
        {
            return;
        }

        _held = coin;
        _stopPrice = price * (1m - TrafficLight.StopDistance(forecast));
        if (_rebalance is { IsClosed: false })
        {
            return;
        }

        _rebalance = null;
        decimal holding = coin * price;
        decimal target = _coolOff > 0 ? 0m : weight * equity;
        if (Config.Rule == HoldingRule.BuyAndHold && _bought)
        {
            target = holding;
        }

        decimal gap = target - holding;
        bool inBand = Math.Abs(gap) < Config.RebalanceBand * equity;

        // Bought once: an opening order the venue fills only in part is topped up until the holding is inside the band,
        // and from then on this control is never traded.
        if (Config.Rule == HoldingRule.BuyAndHold && inBand && coin > 0m)
        {
            _bought = true;
            return;
        }

        bool due = !inBand || (reading.MultiplierRose && gap < 0m) || (target == 0m && coin > 0m);
        if (due && gap < 0m && Send(OrderSide.Sell, Math.Min(-gap / price, coin)))
        {
            return;
        }

        // The old holding stays protected while a purchase waits for the open; the fill then widens the stop.
        Protect();
        if (due && gap > 0m)
        {
            Send(OrderSide.Buy, gap / price);
        }
    }

    /// <summary>Sends one order for the next open. Returns false when the amount is smaller than the venue would take.</summary>
    private bool Send(OrderSide side, decimal amount)
    {
        Instrument instrument = _instrument!;
        Quantity quantity = instrument.MakeQuantity(amount);
        if (TooSmall(quantity))
        {
            return false;
        }

        // A resting stop holds the coin it would sell, so it comes off before a sale of that same coin.
        if (side == OrderSide.Sell)
        {
            TakeStopOff();
        }

        _rebalance = OrderFactory.MarketToLimit(Config.MarketKey, side, quantity, TimeInForce.AtTheOpen, tags: ["rebalance"]);
        SubmitOrder(_rebalance);
        return true;
    }

    /// <summary>Keeps one reduce-only sell stop for the whole holding at the price set at the last close.</summary>
    private void Protect()
    {
        if (!UsesStop || _coolOff > 0 || _instrument is not { } instrument)
        {
            return;
        }

        Quantity quantity = instrument.MakeQuantity(_held);
        Price trigger = instrument.MakePrice(_stopPrice);
        if (TooSmall(quantity) || trigger.Value <= 0m)
        {
            TakeStopOff();
            return;
        }

        if (_stop is null or { IsClosed: true })
        {
            _stop = OrderFactory.StopMarket(Config.MarketKey, OrderSide.Sell, quantity, trigger, reduceOnly: true, tags: ["stop"]);
            SubmitOrder(_stop);
            return;
        }

        if (_stop.IsPending || _stop.IsInflight)
        {
            return;
        }

        if (_stop.Quantity.Value != quantity.Value || _stop.TriggerPrice?.Value != trigger.Value)
        {
            ModifyOrder(_stop, quantity, triggerPrice: trigger);
        }
    }

    private void TakeStopOff()
    {
        if (_stop is { IsClosed: false } stop && !stop.IsPending)
        {
            CancelOrder(stop);
        }

        _stop = null;
    }

    private bool TooSmall(Quantity quantity) =>
        quantity.Value <= 0m || (_instrument!.MinQuantity is { } min && quantity.Value < min.Value);

    protected override void OnOrderFilled(OrderFilled e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // The account's own balance is published after this event, so the holding is carried forward from the fill.
        _held += e.OrderSide == OrderSide.Buy ? e.LastQty.Value : -e.LastQty.Value;
        if (_stop is not null && e.ClientOrderId == _stop.ClientOrderId)
        {
            Log.LogWarning("Stop filled {Qty} @ {Px}. Nothing is held for the next {Days} daily closes.", e.LastQty, e.LastPx, Config.CoolOffDays);

            // The close of the stop's own candle is still to come and does not count as one of the closes to wait for.
            _coolOff = Config.CoolOffDays + 1;
            if (_rebalance is { IsClosed: false } waiting && !waiting.IsPending)
            {
                CancelOrder(waiting);
            }

            return;
        }

        if (_rebalance is not null && e.ClientOrderId == _rebalance.ClientOrderId)
        {
            Protect();
        }
    }

    protected override void OnOrderExpired(OrderExpired e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // A sale that found no volume at the open took the stop off for nothing: put it back for the rest of the day.
        if (_rebalance is not null && e.ClientOrderId == _rebalance.ClientOrderId)
        {
            Protect();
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

    protected override IDictionary<string, byte[]> OnSave()
    {
        string text = string.Create(CultureInfo.InvariantCulture, $"{_coolOff}|{(_bought ? 1 : 0)}|{_light.Snapshot()}");
        return new Dictionary<string, byte[]>(StringComparer.Ordinal) { [StateKey] = Encoding.UTF8.GetBytes(text) };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.TryGetValue(StateKey, out byte[]? bytes))
        {
            return;
        }

        string[] parts = Encoding.UTF8.GetString(bytes).Split('|');
        _coolOff = int.Parse(parts[0], CultureInfo.InvariantCulture);
        _bought = parts[1] == "1";
        _light.Restore(parts[2]);
    }
}
