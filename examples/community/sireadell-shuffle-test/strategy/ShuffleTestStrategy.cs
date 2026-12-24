using System.Globalization;
using System.Text;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Sireadell.ShuffleTest;

/// <summary>
/// Buys a week that rose only when the order of its moves was unusually smooth: when at most 5 % of 999 random
/// reorderings of the same moves had as small a worst fall. The same reorderings say how far the price may fall by
/// luck of the draw, and that distance is the stop and sets the size.
/// </summary>
/// <remarks>
/// One decision per closed bar, one position at a time, long only, no adding. Entries and time exits are orders for the
/// next bar's open. Every order that sells is reduce-only: a fill is reported before the account balance is updated, so
/// a plain sell sent from the fill handler would be refused for coins the account does not show yet.
/// </remarks>
public sealed class ShuffleTestStrategy : Strategy<ShuffleTestConfig>
{
    private const string StateKey = "shuffle";

    private readonly Queue<decimal> _closes = new();
    private Instrument? _instrument;
    private StopTrail? _trail;
    private Order? _entry;
    private Order? _stop;
    private Order? _exit;
    private ClientOrderId? _savedStop;
    private long _lastBar;
    private bool _leaving;
    private bool _stopping;

    public ShuffleTestStrategy(ShuffleTestConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Require(config.Window >= 2, nameof(config.Window), config.Window, "at least 2");
        Require(config.Shuffles >= 1, nameof(config.Shuffles), config.Shuffles, "at least 1");
        Require(config.PassLevel is > 0m and < 1m, nameof(config.PassLevel), config.PassLevel, "between 0 and 1");
        Require(config.StopQuantile is > 0m and <= 1m, nameof(config.StopQuantile), config.StopQuantile, "above 0 and at most 1");
        Require(config.RiskFraction is > 0m and < 1m, nameof(config.RiskFraction), config.RiskFraction, "between 0 and 1");
        Require(config.MaxExposure is > 0m and < 1m, nameof(config.MaxExposure), config.MaxExposure, "between 0 and 1");
        Require(config.MaxBarsHeld >= 1, nameof(config.MaxBarsHeld), config.MaxBarsHeld, "at least 1");
        Require(Enum.IsDefined(config.Mode), nameof(config.Mode), config.Mode, "gate, off or placebo");
    }

    /// <summary>The last window that was tested, for tests and logs. Null until a rising window has been seen.</summary>
    public ShuffleReading? LastReading { get; private set; }

    protected override void OnStart()
    {
        _stopping = false;
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        if (_instrument is not CurrencyPair)
        {
            Log.LogError("{MarketKey} is not a spot pair; this strategy buys a coin with cash.", Config.MarketKey);
            _instrument = null;
            return;
        }

        if (_savedStop is { } id)
        {
            _stop = Cache.Order(id);
            _savedStop = null;
        }

        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || bar.EventTime.Value <= _lastBar || bar.Close.Value <= 0m)
        {
            return;
        }

        _lastBar = bar.EventTime.Value;
        decimal close = bar.Close.Value;
        _closes.Enqueue(close);
        while (_closes.Count > Config.Window + 1)
        {
            _closes.Dequeue();
        }

        Quantity held = Held();
        if (held.Value > 0m)
        {
            Manage(close, held);
            return;
        }

        if (IsWorking(_entry) || IsWorking(_exit))
        {
            return;
        }

        if (IsWorking(_stop))
        {
            // Nothing is left for it to sell. It must be gone before another position is opened.
            Cancel(_stop!);
            return;
        }

        _trail = null;
        _entry = null;
        _stop = null;
        _exit = null;
        _leaving = false;
        Look(bar);
    }

    /// <summary>Tests the window that ends with this bar and buys if it passes.</summary>
    private void Look(Bar bar)
    {
        if (_closes.Count <= Config.Window)
        {
            return;
        }

        double[] returns = ShuffleRule.LogReturns([.. _closes]);
        double net = returns.Sum();
        if (net <= 0d)
        {
            return;
        }

        ulong seed = ShuffleRule.SeedFor(Config.Seed, bar.EventTime.Value);
        ShuffleReading reading = ShuffleRule.Read(returns, Config.Shuffles, Config.StopQuantile, seed, Config.Mode == EntryMode.Placebo);
        LastReading = reading;

        string decision = reading.Room <= 0d ? "no stop distance"
            : Config.Mode != EntryMode.Off && !reading.Passes(Config.PassLevel) ? "order not unusual"
            : Buy(bar.Close.Value, reading.Room) ? "buy" : "too small to buy";
        Log.LogInformation(
            "{Time} net {Net:F6} actual {Actual:F6} room {Room:F6} p {P} {Decision}",
            bar.EventTime, net, reading.Actual, reading.Room, reading.PassShare, decision);
    }

    private bool Buy(decimal close, double room)
    {
        Instrument instrument = _instrument!;
        decimal equity = Portfolio.Account(Config.MarketKey.Venue)?.BalanceTotal(instrument.QuoteCurrency)?.Amount ?? 0m;
        Quantity quantity = instrument.MakeQuantity(ShuffleRule.Size(equity, close, room, Config.RiskFraction, Config.MaxExposure));
        if (quantity.Value <= 0m
            || (instrument.MinQuantity is { } lot && quantity.Value < lot.Value)
            || (instrument.MinNotional is { } value && quantity.Value * close < value.Amount))
        {
            return false;
        }

        _trail = new StopTrail(room, close);
        _entry = OrderFactory.MarketToLimit(Config.MarketKey, OrderSide.Buy, quantity, TimeInForce.AtTheOpen, tags: ["entry"]);
        SubmitOrder(_entry);
        return true;
    }

    private void Manage(decimal close, Quantity held)
    {
        if (_trail is null)
        {
            // Only possible if the position was opened by something else, or its saved state was lost.
            Log.LogError("{Held} is held with no stop distance on record. Selling it at the next open.", held);
            _leaving = true;
        }
        else
        {
            _trail.OnClose(close);
            _leaving |= _trail.BarsHeld >= Config.MaxBarsHeld;
        }

        if (IsWorking(_exit))
        {
            return;
        }

        if (_leaving)
        {
            Leave(held);
        }
        else
        {
            KeepStop(held);
        }
    }

    /// <summary>Takes the stop off first. The sale is sent once the venue has confirmed that, from <see cref="OnOrderCanceled"/>.</summary>
    private void Leave(Quantity held)
    {
        if (IsWorking(_entry))
        {
            Cancel(_entry!);
        }

        if (IsWorking(_stop))
        {
            Cancel(_stop!);
            return;
        }

        SellAtOpen(held);
    }

    private void SellAtOpen(Quantity held)
    {
        _exit = OrderFactory.MarketToLimit(
            Config.MarketKey, OrderSide.Sell, held, TimeInForce.AtTheOpen, reduceOnly: true, tags: [_trail is null ? "exit:unknown" : "exit:time"]);
        SubmitOrder(_exit);
    }

    private void SellNow(Quantity held)
    {
        _leaving = true;
        _exit = OrderFactory.Market(Config.MarketKey, OrderSide.Sell, held, reduceOnly: true, tags: ["exit:past-stop"]);
        SubmitOrder(_exit);
    }

    /// <summary>One resting stop for everything held. Its price only ever rises, because the highest close only rises.</summary>
    private void KeepStop(Quantity held)
    {
        Price trigger = _instrument!.MakePrice(_trail!.Level);
        if (!IsWorking(_stop))
        {
            _stop = OrderFactory.StopMarket(Config.MarketKey, OrderSide.Sell, held, trigger, reduceOnly: true, tags: ["stop"]);
            SubmitOrder(_stop);
            return;
        }

        // A stop that has begun to fill is already selling. Leave it alone.
        Order stop = _stop!;
        if (stop.IsPending || stop.IsInflight || stop.FilledQuantity.Value > 0m)
        {
            return;
        }

        decimal current = stop.TriggerPrice?.Value ?? 0m;
        if (trigger.Value > current || stop.Quantity.Value != held.Value)
        {
            ModifyOrder(stop, held, triggerPrice: trigger.Value > current ? trigger : stop.TriggerPrice);
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (_stopping || _instrument is null || _trail is null || !Is(_entry, e.ClientOrderId))
        {
            return;
        }

        Quantity held = Held();
        if (held.Value <= 0m || IsWorking(_exit))
        {
            return;
        }

        if (e.LastPx.Value <= _instrument.MakePrice(_trail.Level).Value)
        {
            if (IsWorking(_stop))
            {
                _leaving = true;
                Cancel(_stop!);
                return;
            }

            SellNow(held);
            return;
        }

        KeepStop(held);
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (_stopping || !_leaving || !Is(_stop, e.ClientOrderId) || IsWorking(_exit))
        {
            return;
        }

        Quantity held = Held();
        if (held.Value > 0m)
        {
            SellAtOpen(held);
        }
    }

    protected override void OnOrderExpired(OrderExpired e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // A bar too thin to take the whole sale leaves a rest. It is tried again at every open, with a stop in between.
        if (_stopping || _trail is null || !Is(_exit, e.ClientOrderId) || _exit!.Type != OrderType.MarketToLimit)
        {
            return;
        }

        Quantity held = Held();
        if (held.Value > 0m)
        {
            KeepStop(held);
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        ArgumentNullException.ThrowIfNull(e);
        StopRefused(e.ClientOrderId, e.Reason);
    }

    protected override void OnOrderDenied(OrderDenied e)
    {
        ArgumentNullException.ThrowIfNull(e);
        StopRefused(e.ClientOrderId, e.Reason);
    }

    /// <summary>A stop can be refused because the price is already through it. The position is not kept without one.</summary>
    private void StopRefused(ClientOrderId id, string reason)
    {
        if (_stopping || !Is(_stop, id))
        {
            return;
        }

        Quantity held = Held();
        if (held.Value > 0m)
        {
            Log.LogWarning("Stop refused ({Reason}). Selling {Held} at once.", reason, held);
            _stop = null;
            SellNow(held);
        }
    }

    /// <summary>What this strategy holds, in whole lots. A rest too small to sell counts as nothing.</summary>
    private Quantity Held()
    {
        decimal sum = 0m;
        foreach (Position position in Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId))
        {
            sum += position.SignedQuantity;
        }

        Quantity lots = _instrument!.MakeQuantity(Math.Max(0m, sum));
        return _instrument.MinQuantity is { } min && lots.Value < min.Value ? _instrument.MakeQuantity(0m) : lots;
    }

    private void Cancel(Order order)
    {
        if (!order.IsPending)
        {
            CancelOrder(order);
        }
    }

    private static bool IsWorking(Order? order) => order is { IsClosed: false };

    private static bool Is(Order? order, ClientOrderId id) => order is not null && order.ClientOrderId == id;

    protected override void OnStop()
    {
        _stopping = true;
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        Quantity held = Held();
        if (held.Value > 0m)
        {
            Log.LogWarning("Stopped with {Held} still held and no stop at the venue.", held);
        }
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        CultureInfo plain = CultureInfo.InvariantCulture;
        StringBuilder text = new();
        text.Append(_lastBar.ToString(plain)).Append(';');
        text.AppendJoin(',', _closes.Select(c => c.ToString(plain))).Append(';');
        if (_trail is { } trail)
        {
            text.Append(trail.Room.ToString("R", plain)).Append(',').Append(trail.PeakClose.ToString(plain)).Append(',').Append(trail.BarsHeld.ToString(plain));
        }

        text.Append(';').Append(_leaving ? '1' : '0').Append(';').Append(IsWorking(_stop) ? _stop!.ClientOrderId.Value : string.Empty);
        return new Dictionary<string, byte[]>(StringComparer.Ordinal) { [StateKey] = Encoding.UTF8.GetBytes(text.ToString()) };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.TryGetValue(StateKey, out byte[]? bytes))
        {
            return;
        }

        CultureInfo plain = CultureInfo.InvariantCulture;
        string[] parts = Encoding.UTF8.GetString(bytes).Split(';', 5);
        _lastBar = long.Parse(parts[0], plain);
        _closes.Clear();
        foreach (string close in parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries).TakeLast(Config.Window + 1))
        {
            _closes.Enqueue(decimal.Parse(close, plain));
        }

        string[] trail = parts[2].Split(',');
        _trail = trail.Length == 3
            ? new StopTrail(double.Parse(trail[0], plain), decimal.Parse(trail[1], plain), int.Parse(trail[2], plain))
            : null;
        _leaving = parts[3] == "1";
        _savedStop = parts[4].Length > 0 ? new ClientOrderId(parts[4]) : null;
    }

    private static void Require(bool met, string name, object value, string expected)
    {
        if (!met)
        {
            throw new ArgumentOutOfRangeException(name, value, $"{name} must be {expected}.");
        }
    }
}
