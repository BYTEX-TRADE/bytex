using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Sireadell.FiveHundredManagers;

/// <summary>
/// Asks <see cref="Rule"/> once a day which share of the account each coin should have, and trades to it at the next open.
/// </summary>
/// <remarks>
/// Spot, long only, no loan. Sales go first. Purchases that need their money go out a day later, because an account
/// cannot spend money it does not have yet. A coin with no candle pauses the day; after two whole days without one the
/// others go on and it is left alone until it trades again.
/// </remarks>
public sealed class FiveHundredManagersStrategy : Strategy<FiveHundredManagersConfig>
{
    private const long Day = 86_400_000_000_000L;
    private const decimal Spend = 0.98m;
    private const decimal MinOrder = 10m;

    private readonly Venue _venue;
    private readonly Slot[] _slots;
    private readonly Rule _rule;
    private readonly DateOnly _tradeFrom;
    private History _history;
    private double[]? _target;
    private bool _unfinished;
    private long _decided = -1;

    public FiveHundredManagersStrategy(FiveHundredManagersConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Coins is not { Count: > 0 } || config.Coins.Distinct(StringComparer.Ordinal).Count() != config.Coins.Count)
        {
            throw new ArgumentException("Coins must be one or more different coins.", nameof(config));
        }

        if (config.Band is not (>= 0 and < 1))
        {
            throw new ArgumentException("Band must be from 0 to below 1.", nameof(config));
        }

        _venue = new Venue(config.Venue);
        _slots = [.. config.Coins.Select(code => new Slot(new MarketKey(new Symbol(code + "USDT"), _venue), Currency.FromCode(code)))];
        _tradeFrom = DateOnly.ParseExact(config.TradeFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        _rule = new Rule(config.Mode, config.Seed);
        _history = new History(_slots.Length);
    }

    /// <summary>The shares last asked for, in the order of the coins. Null before the first decision.</summary>
    public IReadOnlyList<double>? Target => _target;

    protected override void OnStart()
    {
        foreach (Slot slot in _slots)
        {
            slot.Instrument = Cache.Instrument(slot.Market);
            if (slot.Instrument is null)
            {
                Log.LogError("{Market} is not in the run. No data will be subscribed.", slot.Market);
                return;
            }
        }

        foreach (Slot slot in _slots)
        {
            SubscribeBars(new CandleSeries(slot.Market, new SamplingRule(1, SamplingMethod.Day, PriceType.Last)));
        }
    }

    protected override void OnBar(Bar bar)
    {
        Slot? slot = Array.Find(_slots, s => s.Market == bar.CandleSeries.MarketKey);
        if (slot is null)
        {
            return;
        }

        long at = bar.EventTime.Value;
        double close = (double)bar.Close.Value;
        slot.Candle = new Candle((double)bar.Open.Value, (double)bar.High.Value, (double)bar.Low.Value, close, (double)bar.Volume.Value * close);
        slot.At = at;

        // The last candle of the day decides, once. A coin seen in the last two days is waited for.
        if (_decided != at && _slots.All(s => s.At == at || (_history.Count > 0 && s.At < at - (2 * Day))))
        {
            _decided = at;
            EndOfDay(at);
        }
    }

    private void EndOfDay(long at)
    {
        // A candle is stamped with the moment it ends, which is the start of the next day.
        DateOnly day = DateOnly.FromDateTime(DateTime.UnixEpoch.AddTicks((at - Day) / 100));
        _history.Add(day, [.. _slots.Select(s => s.At == at ? s.Candle : new Candle(s.Candle.Close, s.Candle.Close, s.Candle.Close, s.Candle.Close, 0))]);

        foreach (Slot slot in _slots)
        {
            if (slot.Order is { IsClosed: false })
            {
                CancelOrder(slot.Order);
            }

            slot.Order = null;
        }

        if (day < _tradeFrom)
        {
            return;
        }

        if (_rule.Decide(_history) is { } shares)
        {
            if (shares.Length != _slots.Length || shares.Any(s => s is not (>= 0 and <= 1)) || shares.Sum() > 1.000001)
            {
                throw new InvalidOperationException("The rule must give each coin a share from 0 to 1, and no more than 1 in all.");
            }

            _target = shares;
            _unfinished = Trade(at, purchasesOnly: false);
        }
        else if (_unfinished)
        {
            Trade(at, purchasesOnly: true);
            _unfinished = false;
        }
    }

    /// <summary>Sends the orders that lead to the target. True when purchases had to wait for the money of sales.</summary>
    private bool Trade(long at, bool purchasesOnly)
    {
        if (_target is null || Portfolio.Account(_venue) is not { } account)
        {
            return false;
        }

        decimal cash = account.BalanceTotal(Currencies.USDT)?.Amount ?? 0m;
        decimal[] held = [.. _slots.Select(s => account.BalanceTotal(s.Currency)?.Amount ?? 0m)];
        decimal equity = cash + _slots.Select((s, i) => held[i] * (decimal)s.Candle.Close).Sum();
        decimal[] change = new decimal[_slots.Length];
        for (int i = 0; i < _slots.Length; i++)
        {
            decimal wanted = (decimal)_target[i] * Spend * equity;
            decimal value = wanted - (held[i] * (decimal)_slots[i].Candle.Close);
            bool leave = _target[i] == 0 && held[i] > 0m;
            if (_slots[i].At == at && Math.Abs(value) >= MinOrder && (leave || Math.Abs(value) >= (decimal)Config.Band * equity))
            {
                change[i] = value;
            }
        }

        bool sells = false;
        for (int i = 0; i < _slots.Length && !purchasesOnly; i++)
        {
            if (change[i] < 0m)
            {
                sells |= Send(_slots[i], OrderSide.Sell, _target[i] == 0 ? held[i] : Math.Min(held[i], -change[i] / (decimal)_slots[i].Candle.Close));
            }
        }

        decimal needed = change.Where(c => c > 0m).Sum();
        decimal part = needed > 0m ? Math.Min(1m, Math.Max(0m, cash * Spend) / needed) : 0m;
        for (int i = 0; i < _slots.Length; i++)
        {
            if (change[i] * part >= MinOrder)
            {
                Send(_slots[i], OrderSide.Buy, change[i] * part / (decimal)_slots[i].Candle.Close);
            }
        }

        return sells && part < 1m;
    }

    private bool Send(Slot slot, OrderSide side, decimal amount)
    {
        decimal step = slot.Instrument!.SizeIncrement.Value;
        decimal size = Math.Floor(amount / step) * step;
        if (size * (decimal)slot.Candle.Close < MinOrder)
        {
            return false;
        }

        slot.Order = OrderFactory.MarketToLimit(slot.Market, side, slot.Instrument.MakeQuantity(size), TimeInForce.AtTheOpen);
        SubmitOrder(slot.Order);
        return true;
    }

    protected override void OnStop()
    {
        // The coins are kept: selling them is a decision for the owner of the account. Only open orders go.
        foreach (Slot slot in _slots.Where(s => s.Order is { IsClosed: false }))
        {
            CancelOrder(slot.Order!);
        }
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        // The rule keeps nothing of its own: the same history always gives the same answer.
        Saved saved = new(
            [.. Enumerable.Range(0, _history.Count).Select(i => _history.Day(_history.Count - 1 - i).DayNumber)],
            [.. Enumerable.Range(0, _history.Count).Select(i => Enumerable.Range(0, _slots.Length).Select(c => _history.At(c, _history.Count - 1 - i)).ToArray())],
            [.. _slots.Select(s => s.At)],
            _target,
            _unfinished,
            _decided);
        return new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["state"] = JsonSerializer.SerializeToUtf8Bytes(saved) };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.TryGetValue("state", out byte[]? bytes) || JsonSerializer.Deserialize<Saved>(bytes) is not { } saved || saved.At.Length != _slots.Length)
        {
            return;
        }

        _history = new History(_slots.Length);
        for (int i = 0; i < saved.Days.Length; i++)
        {
            _history.Add(DateOnly.FromDayNumber(saved.Days[i]), saved.Rows[i]);
        }

        for (int i = 0; i < _slots.Length && saved.Rows.Length > 0; i++)
        {
            _slots[i].At = saved.At[i];
            _slots[i].Candle = saved.Rows[^1][i];
        }

        _target = saved.Target;
        _unfinished = saved.Unfinished;
        _decided = saved.Decided;
    }

    private sealed record Saved(int[] Days, Candle[][] Rows, long[] At, double[]? Target, bool Unfinished, long Decided);

    private sealed class Slot(MarketKey market, Currency currency)
    {
        public MarketKey Market { get; } = market;

        public Currency Currency { get; } = currency;

        public Instrument? Instrument { get; set; }

        public Order? Order { get; set; }

        public Candle Candle { get; set; }

        public long At { get; set; } = -1;
    }
}
