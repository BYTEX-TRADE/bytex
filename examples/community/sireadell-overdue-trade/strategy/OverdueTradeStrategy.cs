using System.Globalization;
using System.Text;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Sireadell.OverdueTrade;

/// <summary>
/// Gives every trade a budget of price movement instead of a number of candles. A price with no trend uses, on
/// average, stop distance x target distance of squared movement before it touches one of the two. A trade that has
/// used that much and touched neither is overdue, and is sold at the next open whatever its profit. The entry uses the
/// same ruler: it buys a fresh high over the last budget of movement.
/// </summary>
/// <remarks>
/// One decision per candle close, from closed candles only, and orders that fill at the next open. The stop and the
/// target rest at the venue from the moment the entry fills. The factory links orders only as a bracket, and a bracket
/// cannot be entered with an at-the-open order, so the strategy itself cancels one when the other has closed the trade.
/// </remarks>
public sealed class OverdueTradeStrategy : Strategy<OverdueTradeConfig>
{
    private const string TradeKey = "trade";
    private const string ClosesKey = "closes";

    private readonly List<decimal> _closes = [];
    private Instrument? _instrument;
    private Order? _entry;
    private Order? _stop;
    private Order? _target;
    private Order? _close;
    private TradeClock? _clock;
    private decimal _held;
    private decimal _cost;
    private bool _overdue;

    public OverdueTradeStrategy(OverdueTradeConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Require(config.StopFraction is > 0m and < 1m, nameof(config.StopFraction), "a share of the entry price between 0 and 1");
        Require(config.TargetFraction > 0m, nameof(config.TargetFraction), "above 0");
        Require(config.OverdueFactor > 0m, nameof(config.OverdueFactor), "above 0");
        Require(config.RiskFraction is > 0m and < 1m, nameof(config.RiskFraction), "a share of equity between 0 and 1");
        Require(config.MaxExposure is > 0m and <= 0.95m, nameof(config.MaxExposure), "above 0 and at most 0.95, so a gap up and the fee still fit in the cash");
        Require(config.MaxBars > 0, nameof(config.MaxBars), "above 0");
    }

    /// <summary>What the open trade has used, or null when there is none. For tests and logs.</summary>
    public TradeClock? OpenTrade => _clock;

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
        if (_instrument is null)
        {
            return;
        }

        Remember(bar.Close.Value);

        // An at-the-open order is finished once its candle has closed. This is only for a venue that says otherwise.
        if (_held > 0m && _entry is { IsClosed: false } late)
        {
            CancelOrder(late);
        }

        if (_held > 0m)
        {
            Hold(bar);
        }
        else if (_entry is not { IsClosed: false })
        {
            LookForEntry(bar);
        }
    }

    private void Hold(Bar bar)
    {
        if (_clock is null)
        {
            return;
        }

        _clock.Add(bar.Close.Value);
        if (!_overdue)
        {
            if (!_clock.IsOverdue(Config.ExitClock, Config.StopFraction, Config.TargetFraction, Config.OverdueFactor, Config.MaxBars))
            {
                return;
            }

            _overdue = true;
            Log.LogInformation("Overdue after {Bars} candles: used {Used} from {Entry}. Selling at the next open.", _clock.Bars, _clock.Used, _clock.EntryPrice);
            Cancel(_target);
        }

        // The stop stays until the trade is flat: the venue may fill only part of the sale at one open, and what is
        // left is offered again at the next.
        if (_close is { IsClosed: false })
        {
            return;
        }

        Quantity quantity = _instrument!.MakeQuantity(_held);
        _close = OrderFactory.MarketToLimit(Config.MarketKey, OrderSide.Sell, quantity, TimeInForce.AtTheOpen, reduceOnly: true, tags: ["overdue"]);
        SubmitOrder(_close);
    }

    private void LookForEntry(Bar bar)
    {
        if (!MovementRule.IsEntry(_closes, Config.StopFraction, Config.TargetFraction))
        {
            return;
        }

        Instrument instrument = _instrument!;
        decimal equity = Portfolio.Account(Config.MarketKey.Venue)?.BalanceTotal(instrument.QuoteCurrency)?.Amount ?? 0m;
        decimal share = MovementRule.Share(Config.RiskFraction, Config.StopFraction, Config.MaxExposure);
        Quantity quantity = instrument.MakeQuantity(Math.Max(0m, share * equity / bar.Close.Value));
        if (TooSmall(quantity.Value))
        {
            return;
        }

        _entry = OrderFactory.MarketToLimit(Config.MarketKey, OrderSide.Buy, quantity, TimeInForce.AtTheOpen, tags: ["entry"]);
        SubmitOrder(_entry);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (_entry is not null && e.ClientOrderId == _entry.ClientOrderId)
        {
            _held += e.LastQty.Value;
            _cost += e.LastQty.Value * e.LastPx.Value;
            _clock = new TradeClock(_cost / _held);
            PlaceExits(_clock.EntryPrice);
            return;
        }

        if (!Is(_stop, e) && !Is(_target, e) && !Is(_close, e))
        {
            return;
        }

        _held -= e.LastQty.Value;
        if (!TooSmall(_held))
        {
            return;
        }

        // Flat. Whatever else was resting for this trade has nothing left to sell.
        Order?[] resting = [_stop, _target, _close];
        _stop = _target = _close = _entry = null;
        _clock = null;
        _held = 0m;
        _cost = 0m;
        _overdue = false;
        foreach (Order? order in resting)
        {
            if (!Is(order, e))
            {
                Cancel(order);
            }
        }
    }

    /// <summary>Both exits for what is held, resting from the fill on, so the candle of the entry is covered too.</summary>
    private void PlaceExits(decimal entryPrice)
    {
        Instrument instrument = _instrument!;
        Cancel(_stop);
        Cancel(_target);
        Quantity quantity = instrument.MakeQuantity(_held);
        _stop = OrderFactory.StopMarket(Config.MarketKey, OrderSide.Sell, quantity, instrument.MakePrice(entryPrice * (1m - Config.StopFraction)), reduceOnly: true, tags: ["stop"]);
        _target = OrderFactory.Limit(Config.MarketKey, OrderSide.Sell, quantity, instrument.MakePrice(entryPrice * (1m + Config.TargetFraction)), reduceOnly: true, tags: ["target"]);
        SubmitOrder(_stop);
        SubmitOrder(_target);
    }

    protected override void OnStop()
    {
        // The exits of an open trade are left where they are: a stopped strategy should not leave a position bare.
        Cancel(_entry);
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        string trade = string.Join(';',
            Text(_held), Text(_cost), _overdue ? "1" : "0",
            _clock is null ? "" : Text(_clock.EntryPrice), _clock is null ? "" : Text(_clock.Used),
            _clock is null ? "" : Text(_clock.Previous), _clock is null ? "" : _clock.Bars.ToString(CultureInfo.InvariantCulture),
            _entry?.ClientOrderId.Value ?? "", _stop?.ClientOrderId.Value ?? "", _target?.ClientOrderId.Value ?? "", _close?.ClientOrderId.Value ?? "");
        return new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [TradeKey] = Encoding.UTF8.GetBytes(trade),
            [ClosesKey] = Encoding.UTF8.GetBytes(string.Join(';', _closes.Select(Text))),
        };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.TryGetValue(ClosesKey, out byte[]? closes))
        {
            _closes.Clear();
            _closes.AddRange(Encoding.UTF8.GetString(closes).Split(';', StringSplitOptions.RemoveEmptyEntries).Select(Number));
        }

        if (!state.TryGetValue(TradeKey, out byte[]? trade))
        {
            return;
        }

        string[] f = Encoding.UTF8.GetString(trade).Split(';');
        _held = Number(f[0]);
        _cost = Number(f[1]);
        _overdue = f[2] == "1";
        _clock = f[3].Length == 0 ? null : new TradeClock(Number(f[3]), Number(f[4]), Number(f[5]), int.Parse(f[6], CultureInfo.InvariantCulture));
        _entry = Find(f[7]);
        _stop = Find(f[8]);
        _target = Find(f[9]);
        _close = Find(f[10]);
    }

    private Order? Find(string id) => id.Length == 0 ? null : Cache.Order(new ClientOrderId(id));

    private void Cancel(Order? order)
    {
        if (order is { IsClosed: false })
        {
            CancelOrder(order);
        }
    }

    /// <summary>Keeps enough closes for the longest look-back, and drops old ones in blocks rather than one at a time.</summary>
    private void Remember(decimal close)
    {
        _closes.Add(close);
        if (_closes.Count > 2 * (MovementRule.SearchCap + 1))
        {
            _closes.RemoveRange(0, _closes.Count - (MovementRule.SearchCap + 1));
        }
    }

    private bool TooSmall(decimal quantity) =>
        quantity <= 0m || (_instrument?.MinQuantity is { } min && quantity < min.Value);

    private static bool Is(Order? order, OrderFilled e) => order is not null && order.ClientOrderId == e.ClientOrderId;

    private static void Require(bool holds, string name, string range)
    {
        if (!holds)
        {
            throw new ArgumentOutOfRangeException(name, $"{name} must be {range}.");
        }
    }

    private static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
}
