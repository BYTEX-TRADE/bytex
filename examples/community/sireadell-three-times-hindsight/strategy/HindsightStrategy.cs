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

namespace Sireadell.ThreeTimesHindsight;

/// <summary>
/// Holds a coin and shorts the same number of coins of its perpetual while the coin's <see cref="SwitchBook"/> says on.
/// </summary>
/// <remarks>
/// The book decides at each funding payment. Orders go out at the first hourly close at least half an hour later, when
/// the candles of both legs are in, and fill at the next open. Funding falls due hours apart, so a pair is in place, or
/// gone, well before the next payment.
/// </remarks>
public sealed class HindsightStrategy : Strategy<HindsightConfig>
{
    private const long Hour = 3_600_000_000_000L;
    private const long Day = 24L * Hour;

    /// <summary>The part of the free margin an order may count on. The rest is for fees and a higher open.</summary>
    private const decimal UsableMargin = 0.97m;

    private readonly Coin[] _coins;
    private readonly Dictionary<MarketKey, (Coin Coin, Leg Leg)> _legs = [];
    private readonly Venue _venue;
    private decimal _best;
    private long _brakeUntil = -1;
    private long _day = -1;
    private long _reservedAt = -1;
    private decimal _reserved;

    public HindsightStrategy(HindsightConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Require(config.Coins is { Count: > 0 } && config.Coins.Distinct(StringComparer.Ordinal).Count() == config.Coins.Count, nameof(config.Coins), "one or more different coins");
        Require(config.SpotFee >= 0m && config.PerpFee >= 0m && config.SpotFee + config.PerpFee > 0m, nameof(config.SpotFee), "0 or more, and with PerpFee above 0");
        Require(config.BucketScale > 0m, nameof(config.BucketScale), "above 0");
        Require(config.Slot > 0m && config.Slot * config.Coins.Count < 1m, nameof(config.Slot), "above 0, and below 1 over all coins");
        Require(config.ResizeBand > 0m, nameof(config.ResizeBand), "above 0");
        Require(config.MaxSlot == 0m || config.MaxSlot > config.Slot, nameof(config.MaxSlot), "0, or above Slot");
        Require(config.Brake is > 0m and < 1m, nameof(config.Brake), "between 0 and 1");
        Require(config.BrakeDays > 0, nameof(config.BrakeDays), "above 0");
        _venue = new Venue(config.Venue);
        _coins = [.. config.Coins.Select(code => new Coin(code, _venue, new SwitchBook(config.Rule, config.SpotFee + config.PerpFee, config.BucketScale)))];
        foreach (Coin coin in _coins)
        {
            _legs[coin.Spot.Market] = (coin, coin.Spot);
            _legs[coin.Perp.Market] = (coin, coin.Perp);
        }
    }

    /// <summary>The book of one coin. For tests and logs.</summary>
    public SwitchBook Book(string code) => _coins.Single(c => c.Code == code).Book;

    protected override void OnStart()
    {
        foreach ((_, Leg leg) in _legs.Values)
        {
            leg.Instrument = Cache.Instrument(leg.Market);
            if (leg.Instrument is null)
            {
                Log.LogError("{Market} is not in the run. No data will be subscribed.", leg.Market);
                return;
            }
        }

        foreach (Coin coin in _coins)
        {
            SubscribeBars(Candles(coin.Spot.Market));
            SubscribeBars(Candles(coin.Perp.Market));
            SubscribeFundingRates(coin.Perp.Market);
        }
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (!_legs.TryGetValue(update.MarketKey, out (Coin Coin, Leg Leg) found))
        {
            return;
        }

        Coin coin = found.Coin;
        if (coin.Book.Add(update.EventTime.Value, update.Rate))
        {
            coin.ChangedAt = update.EventTime.Value;
            Log.LogInformation("{Coin} {State} at {Time}: cost {Cost}, spill {Spill}, switches {Switches}",
                coin.Code, coin.Book.On ? "on" : "off", update.EventTime, coin.Book.Cost, coin.Book.Spill, coin.Book.Switches);
        }
    }

    protected override void OnBar(Bar bar)
    {
        if (!_legs.TryGetValue(bar.CandleSeries.MarketKey, out (Coin Coin, Leg Leg) found))
        {
            return;
        }

        long at = bar.EventTime.Value;
        CheckBrake(at);
        found.Leg.Close = bar.Close.Value;
        found.Leg.At = at;
        if (found.Coin.Spot.At == found.Coin.Perp.At)
        {
            Act(found.Coin, at);
        }
    }

    /// <summary>
    /// Midnight's equity is judged when the first later candle comes, because only then are all of midnight's closes in.
    /// </summary>
    private void CheckBrake(long at)
    {
        long day = (at - 1) / Day;
        if (day == _day)
        {
            return;
        }

        bool first = _day < 0;
        _day = day;
        if (Equity() is not { } equity)
        {
            return;
        }

        if (first)
        {
            _best = equity;
            return;
        }

        if (_brakeUntil >= 0)
        {
            if (day < _brakeUntil)
            {
                return;
            }

            _brakeUntil = -1;
            _best = equity;
        }

        _best = Math.Max(_best, equity);
        if (equity < (1m - Config.Brake) * _best)
        {
            _brakeUntil = day + Config.BrakeDays;
            Log.LogWarning("Brake: equity {Equity} against a best daily close of {Best}. Every pair is closed for {Days} days.", equity, _best, Config.BrakeDays);
        }
    }

    private void Act(Coin coin, long at)
    {
        if (coin.Spot.Working || coin.Perp.Working)
        {
            return;
        }

        decimal spot = coin.Spot.Held;
        decimal perp = -coin.Perp.Held;
        bool hedged = Config.Rule != SwitchRule.CoinOnly;
        long month = Month(at);
        if (_brakeUntil >= 0 || !coin.Book.On)
        {
            if (spot != 0m || perp != 0m)
            {
                // A change of mind waits until the payment that caused it is well past. The brake does not wait.
                if (_brakeUntil >= 0 || at - coin.ChangedAt >= Hour / 2)
                {
                    Trade(coin, -spot, hedged ? -perp : 0m);
                }
            }

            return;
        }

        if (spot == 0m && perp == 0m)
        {
            if (at - coin.ChangedAt >= Hour / 2 && at >= coin.RetryAt && Equity() is { } equity)
            {
                decimal size = Affordable(coin, at, Round(coin, Config.Slot * equity / coin.Spot.Close));
                if (size > 0m)
                {
                    coin.Month = month;
                    coin.RetryAt = at + Day;
                    Trade(coin, size, hedged ? size : 0m);
                }
            }

            return;
        }

        if (hedged && spot != perp)
        {
            // One leg filled less than the other. Never add to the small one: cut the large one.
            decimal both = Math.Min(spot, perp);
            Trade(coin, both - spot, both - perp);
            return;
        }

        if (Config.MaxSlot > 0m && hedged && Equity() is { } worth && spot * coin.Spot.Close > Config.MaxSlot * worth)
        {
            decimal cut = Round(coin, spot - Math.Max(0m, Config.Slot * worth / coin.Spot.Close));
            Trade(coin, -cut, -cut);
            return;
        }

        // The pair is left alone from one month to the next, so that its fees stay rare.
        if (month != coin.Month && Equity() is { } now)
        {
            coin.Month = month;
            decimal target = Config.Slot * now / coin.Spot.Close;
            if (Config.Rule != SwitchRule.CoinOnly && Math.Abs((spot / target) - 1m) > Config.ResizeBand)
            {
                decimal change = target > spot ? Affordable(coin, at, Round(coin, target - spot)) : -Round(coin, spot - target);
                Trade(coin, change, change);
            }
        }
    }

    /// <summary>Changes the coins held and the coins short by these amounts, at the next open.</summary>
    private void Trade(Coin coin, decimal spot, decimal perp)
    {
        Send(coin.Spot, spot > 0m ? OrderSide.Buy : OrderSide.Sell, Math.Abs(spot), reduce: spot < 0m);
        Send(coin.Perp, perp > 0m ? OrderSide.Sell : OrderSide.Buy, Math.Abs(perp), reduce: perp < 0m);
    }

    private void Send(Leg leg, OrderSide side, decimal amount, bool reduce)
    {
        Quantity quantity = leg.Instrument!.MakeQuantity(amount);
        if (quantity.IsZero)
        {
            return;
        }

        leg.Order = OrderFactory.MarketToLimit(leg.Market, side, quantity, TimeInForce.AtTheOpen, reduceOnly: reduce);
        SubmitOrder(leg.Order);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (_legs.TryGetValue(e.MarketKey, out (Coin Coin, Leg Leg) found))
        {
            found.Leg.Fill(e.OrderSide == OrderSide.Buy ? e.LastQty.Value : -e.LastQty.Value, e.LastPx.Value);
        }
    }

    protected override void OnStop()
    {
        // Pairs stay on: a hedged position needs no watching, and closing it would cost a fee nobody asked for.
        foreach ((_, Leg leg) in _legs.Values)
        {
            if (leg.Working)
            {
                CancelOrder(leg.Order!);
            }
        }
    }

    /// <summary>Settled money plus the open profit of every leg at its last close.</summary>
    private decimal? Equity()
    {
        if (Portfolio.Account(_venue)?.BalanceTotal(Currencies.USDT) is not { } balance)
        {
            return null;
        }

        return balance.Amount + _legs.Values.Sum(l => l.Leg.Held * (l.Leg.Close - l.Leg.Average));
    }

    /// <summary>
    /// The part of a purchase of both legs that the free margin can carry. Spot is paid in full and the perpetual at the
    /// venue's leverage. Coins that decide at the same hour share what is free, first come first served.
    /// </summary>
    private decimal Affordable(Coin coin, long at, decimal size)
    {
        if (Portfolio.Account(_venue) is not MarginAccount account || account.BalanceFree(Currencies.USDT) is not { } free)
        {
            return 0m;
        }

        if (_reservedAt != at)
        {
            _reservedAt = at;
            _reserved = 0m;
        }

        decimal perp = Config.Rule == SwitchRule.CoinOnly ? 0m : 1m / Math.Max(1m, account.Leverage(coin.Perp.Market));
        decimal each = (coin.Spot.Close + (coin.Perp.Close * perp)) * (1m + Config.SpotFee + Config.PerpFee);
        decimal room = Math.Max(0m, (UsableMargin * free.Amount) - _reserved) / each;
        decimal fits = size <= room ? size : Round(coin, room);
        _reserved += fits * each;
        return fits;
    }

    /// <summary>Down to a size both legs accept.</summary>
    private static decimal Round(Coin coin, decimal amount)
    {
        decimal step = Math.Max(coin.Spot.Instrument!.SizeIncrement.Value, coin.Perp.Instrument!.SizeIncrement.Value);
        return Math.Floor(amount / step) * step;
    }

    private static CandleSeries Candles(MarketKey market) => new(market, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    private static long Month(long at)
    {
        DateTime time = DateTimeOffset.FromUnixTimeMilliseconds((at - 1) / 1_000_000L).UtcDateTime;
        return (time.Year * 12L) + time.Month;
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        Dictionary<string, byte[]> state = new(StringComparer.Ordinal)
        {
            ["account"] = Bytes(string.Join('|', Of(_best), Of(_brakeUntil), Of(_day))),
        };
        foreach (Coin c in _coins)
        {
            state["book." + c.Code] = Bytes(c.Book.Save());
            state["pair." + c.Code] = Bytes(string.Join('|', Of(c.ChangedAt), Of(c.RetryAt), Of(c.Month), c.Spot.Save(), c.Perp.Save()));
        }

        return state;
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.TryGetValue("account", out byte[]? account))
        {
            return;
        }

        string[] a = Encoding.UTF8.GetString(account).Split('|');
        (_best, _brakeUntil, _day) = (Number(a[0]), Whole(a[1]), Whole(a[2]));
        foreach (Coin c in _coins)
        {
            if (state.TryGetValue("book." + c.Code, out byte[]? book) && state.TryGetValue("pair." + c.Code, out byte[]? pair))
            {
                c.Book.Load(Encoding.UTF8.GetString(book));
                string[] f = Encoding.UTF8.GetString(pair).Split('|');
                (c.ChangedAt, c.RetryAt, c.Month) = (Whole(f[0]), Whole(f[1]), Whole(f[2]));
                c.Spot.Load(f[3], Find);
                c.Perp.Load(f[4], Find);
            }
        }
    }

    private Order? Find(string id) => id.Length == 0 ? null : Cache.Order(new ClientOrderId(id));

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static string Of(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static long Whole(string text) => long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

    private static void Require(bool holds, string name, string range)
    {
        if (!holds)
        {
            throw new ArgumentOutOfRangeException(name, $"{name} must be {range}.");
        }
    }

    /// <summary>One coin: its book and its two legs.</summary>
    private sealed class Coin(string code, Venue venue, SwitchBook book)
    {
        public string Code { get; } = code;

        public SwitchBook Book { get; } = book;

        public Leg Spot { get; } = new(new MarketKey(new Symbol(code + "USDT"), venue));

        public Leg Perp { get; } = new(new MarketKey(new Symbol(code + "USDT-PERP"), venue));

        /// <summary>The payment that last turned the pair on or off.</summary>
        public long ChangedAt { get; set; }

        /// <summary>After an opening order, no second one for a day. It matters only if the first did not fill.</summary>
        public long RetryAt { get; set; }

        /// <summary>The month in which the size was last looked at.</summary>
        public long Month { get; set; }
    }

    /// <summary>One side of a pair, kept from its fills. The perpetual's holding is below zero.</summary>
    private sealed class Leg(MarketKey market)
    {
        public MarketKey Market { get; } = market;

        public Instrument? Instrument { get; set; }

        public Order? Order { get; set; }

        public bool Working => Order is { IsClosed: false };

        public decimal Held { get; private set; }

        public decimal Average { get; private set; }

        public decimal Close { get; set; }

        public long At { get; set; } = -1;

        public void Fill(decimal change, decimal price)
        {
            decimal held = Held + change;
            if (Held == 0m || Math.Sign(change) == Math.Sign(Held))
            {
                Average = ((Held * Average) + (change * price)) / held;
            }

            Held = held;
            if (held == 0m)
            {
                Average = 0m;
            }
        }

        public string Save() => string.Join(';', Of(Held), Of(Average), Of(Close), Of(At), Order?.ClientOrderId.Value ?? "");

        public void Load(string text, Func<string, Order?> find)
        {
            string[] f = text.Split(';');
            (Held, Average, Close, At, Order) = (Number(f[0]), Number(f[1]), Number(f[2]), Whole(f[3]), find(f[4]));
        }
    }
}
