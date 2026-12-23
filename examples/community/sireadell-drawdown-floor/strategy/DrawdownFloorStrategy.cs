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

namespace Sireadell.DrawdownFloor;

/// <summary>
/// Holds the coin in proportion to how far equity is above a floor, and the floor is 90 % of the best equity of the
/// last 30 days. It makes no forecast: it decides how much to hold so that the account cannot knowingly fall more than
/// 10 % below its recent best, and holds more while it is well clear of that line.
/// </summary>
/// <remarks>
/// One decision per bar close. A rebalance is a market-to-limit order for the next bar's open, sent only when the
/// holding is more than <see cref="DrawdownFloorConfig.RebalanceBand"/> of equity away from its target, and never while
/// another rebalance is working. Between rebalances a resting stop sits at the price where equity would reach the floor,
/// so a fall inside a bar is met at the venue rather than at the next close.
/// </remarks>
public sealed class DrawdownFloorStrategy : Strategy<DrawdownFloorConfig>
{
    private const string StateKey = "floor";

    private readonly FloorRule _rule;
    private Instrument? _instrument;
    private Currency? _coin;
    private Order? _rebalance;
    private Order? _stop;
    private bool _bought;

    public DrawdownFloorStrategy(DrawdownFloorConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.RebalanceBand is < 0m or >= 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.RebalanceBand, "The rebalance band is a share of equity between 0 and 1.");
        }

        if (config.Weight is <= 0m or > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), config.Weight, "The control weight is a share of equity between 0 and 1.");
        }

        _rule = new FloorRule(config.Multiplier, config.FloorFraction, config.MaxExposure, config.PeakWindowDays);
    }

    /// <summary>The floor as of the last bar close, for tests and logs.</summary>
    public decimal Floor => _rule.Floor;

    /// <summary>The best equity of the window as of the last bar close.</summary>
    public decimal Peak => _rule.Peak;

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
        decimal cash = account.BalanceTotal(_instrument.QuoteCurrency)?.Amount ?? 0m;
        decimal coin = account.BalanceTotal(_coin)?.Amount ?? 0m;
        decimal equity = cash + (coin * price);
        if (equity <= 0m)
        {
            return;
        }

        _rule.Update(bar.EventTime.Value, equity);

        if (_rebalance is { IsClosed: false })
        {
            return;
        }

        _rebalance = null;
        if (_stop is { IsClosed: true })
        {
            _stop = null;
        }

        decimal held = coin * price;
        decimal target = Config.Rule switch
        {
            HoldingRule.Floor => _rule.Target(equity),
            HoldingRule.ConstantMix => Config.Weight * equity,
            _ => _bought ? held : Config.Weight * equity,
        };

        decimal gap = target - held;
        bool inBand = Math.Abs(gap) < Config.RebalanceBand * equity;

        // The buy-and-hold control is bought once: an opening order the venue fills only in part is topped up on the
        // next bars until the holding is inside the band, and from then on it is never traded.
        if (Config.Rule == HoldingRule.BuyAndHold && inBand && held > 0m)
        {
            _bought = true;
        }

        bool due = !inBand || (target == 0m && held > 0m);
        if (due && Rebalance(gap, coin, price))
        {
            return;
        }

        if (Config.Rule == HoldingRule.Floor && Config.FloorStop)
        {
            KeepStop(cash, coin, price);
        }
    }

    /// <summary>Sends one order for the next open. Returns false when the gap is smaller than the venue would take.</summary>
    private bool Rebalance(decimal gap, decimal coin, decimal price)
    {
        Instrument instrument = _instrument!;
        OrderSide side = gap > 0m ? OrderSide.Buy : OrderSide.Sell;
        decimal amount = Math.Abs(gap) / price;
        if (side == OrderSide.Sell)
        {
            amount = Math.Min(amount, coin);
        }

        Quantity quantity = instrument.MakeQuantity(amount);
        if (quantity.Value <= 0m || (instrument.MinQuantity is { } min && quantity.Value < min.Value))
        {
            return false;
        }

        // A resting stop holds the coin it would sell, so it comes off before a sale of that same coin.
        if (side == OrderSide.Sell && _stop is { IsClosed: false } stop)
        {
            CancelOrder(stop);
            _stop = null;
        }

        _rebalance = OrderFactory.MarketToLimit(Config.MarketKey, side, quantity, TimeInForce.AtTheOpen, tags: ["rebalance"]);
        SubmitOrder(_rebalance);
        return true;
    }

    /// <summary>Keeps one sell stop for the whole holding at the price where equity would meet the floor.</summary>
    private void KeepStop(decimal cash, decimal coin, decimal price)
    {
        Instrument instrument = _instrument!;
        decimal? at = _rule.FloorPrice(cash, coin);
        Quantity quantity = instrument.MakeQuantity(coin);
        bool tooSmall = quantity.Value <= 0m || (instrument.MinQuantity is { } min && quantity.Value < min.Value);
        if (at is not { } level || level >= price || tooSmall)
        {
            if (_stop is { IsClosed: false } idle && !idle.IsPending)
            {
                CancelOrder(idle);
                _stop = null;
            }

            return;
        }

        Price trigger = instrument.MakePrice(level);
        if (_stop is null)
        {
            _stop = OrderFactory.StopMarket(Config.MarketKey, OrderSide.Sell, quantity, trigger, tags: ["floor-stop"]);
            SubmitOrder(_stop);
            return;
        }

        if (_stop.IsPending || _stop.IsInflight)
        {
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
            Log.LogWarning("Floor stop filled {Qty} @ {Px}: the account reached its floor of {Floor}.", e.LastQty, e.LastPx, _rule.Floor);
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
        StringBuilder text = new();
        text.Append(_bought ? '1' : '0');
        foreach ((long at, decimal equity) in _rule.Snapshot())
        {
            text.Append(';').Append(at.ToString(CultureInfo.InvariantCulture)).Append('=').Append(equity.ToString(CultureInfo.InvariantCulture));
        }

        return new Dictionary<string, byte[]>(StringComparer.Ordinal) { [StateKey] = Encoding.UTF8.GetBytes(text.ToString()) };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.TryGetValue(StateKey, out byte[]? bytes))
        {
            return;
        }

        string[] parts = Encoding.UTF8.GetString(bytes).Split(';');
        _bought = parts[0] == "1";
        List<(long, decimal)> entries = [];
        foreach (string part in parts.Skip(1))
        {
            string[] pair = part.Split('=');
            entries.Add((long.Parse(pair[0], CultureInfo.InvariantCulture), decimal.Parse(pair[1], CultureInfo.InvariantCulture)));
        }

        _rule.Restore(entries);
    }
}
