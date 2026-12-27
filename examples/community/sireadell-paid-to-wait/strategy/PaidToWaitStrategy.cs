using System.Globalization;
using System.Text;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Sireadell.PaidToWait;

/// <summary>
/// Holds a coin while its trend is up. While it is down, the coin stays in the account and one coin-margined dated future
/// is sold for its whole dollar value, so the account is worth a fixed number of dollars, written on the ticket.
/// </summary>
/// <remarks>
/// The clock drives it, not the candles: one second after each full hour every candle of that hour is in, whatever order
/// they came in, and orders sent then fill at the next open. The trend is asked once a day, at midnight UTC. In the other
/// hours the hedge is only looked after: what a thin market left unsold is sent again.
/// </remarks>
public sealed class PaidToWaitStrategy : Strategy<PaidToWaitConfig>
{
    private const long Hour = 3_600_000_000_000L;
    private const long Day = 24L * Hour;

    /// <summary>A price older than this is not acted on.</summary>
    private const long Fresh = 2L * Hour;

    /// <summary>Futures are delivered at 08:00 UTC. The switch to the next one is made at midnight of that day.</summary>
    private const long BeforeDelivery = 8L * Hour;

    private readonly Pool[] _pools;
    private readonly Venue _venue;
    private readonly long _from;
    private readonly Dictionary<MarketKey, (Pool Pool, Leg Leg)> _legs = [];

    public PaidToWaitStrategy(PaidToWaitConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Require(config.Coins is { Count: > 0 } && config.Coins.Distinct(StringComparer.Ordinal).Count() == config.Coins.Count, nameof(config.Coins), "one or more different coins");
        Require(config.TrendDays >= 2, nameof(config.TrendDays), "2 or more");
        Require(config.MinDays >= 2, nameof(config.MinDays), "2 or more");
        Require(config.Cushion is >= 0m and < 0.1m, nameof(config.Cushion), "0 or more and below 0.1");
        Require(config.CashCushion is >= 0m and < 0.1m, nameof(config.CashCushion), "0 or more and below 0.1");
        Require(config.Band is > 0m and < 0.1m, nameof(config.Band), "above 0 and below 0.1");
        Require(config.DelayHours is >= 0 and < 8, nameof(config.DelayHours), "0 to 7, or the switch would come after delivery");
        Require(config.SignalLagDays >= 0, nameof(config.SignalLagDays), "0 or more");
        Require(config.Wait != WaitingPlace.Usdt || (config.TradeFrom is not null && config.StartCoins.Count == config.Coins.Count && config.StartCoins.All(c => c > 0m)), nameof(config.StartCoins), "one amount per coin, with a first day, when waiting in USDT");
        _venue = new Venue(config.Venue);
        _from = config.TradeFrom is { } day ? UnixNanos.FromDateTimeOffset(new DateTimeOffset(day, TimeOnly.MinValue, TimeSpan.Zero)).Value : 0L;
        _pools = [.. config.Coins.Select(code => new Pool(code, new Leg(new MarketKey(new Symbol(code + "USDT"), _venue)), new TrendRule(config.TrendDays, config.SignalLagDays)))];
    }

    private bool OnSpot => Config.Wait is WaitingPlace.Usdt;

    protected override void OnStart()
    {
        foreach (Pool pool in _pools)
        {
            pool.Spot.Instrument = Cache.Instrument(pool.Spot.Market);
            if (pool.Spot.Instrument is null)
            {
                Log.LogError("{Market} is not in the run. No data will be subscribed.", pool.Spot.Market);
                return;
            }

            pool.Coin = pool.Spot.Instrument.BaseCurrency!;
            _legs[pool.Spot.Market] = (pool, pool.Spot);
            foreach (Instrument future in Cache.Instruments().Where(i => i.Venue == _venue && i.IsInverse && i.SettlementCurrency.Equals(pool.Coin)))
            {
                bool wanted = Config.Wait switch
                {
                    WaitingPlace.Quarterly => future is CryptoFuture,
                    WaitingPlace.Perpetual => future is CryptoPerpetual,
                    _ => false,
                };
                if (!wanted)
                {
                    continue;
                }

                Leg leg = pool.Shorts.Find(l => l.Market == future.Id) ?? pool.AddShort(future.Id, future.Multiplier.Value);
                leg.Instrument = future;
                leg.Delivery = future is CryptoFuture dated ? dated.Expiration.Value : long.MaxValue;
                _legs[leg.Market] = (pool, leg);
            }

            pool.Shorts.Sort((a, b) => a.Delivery.CompareTo(b.Delivery));
        }

        foreach (MarketKey market in _legs.Keys)
        {
            SubscribeBars(new CandleSeries(market, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last)));
        }

        long next = ((Clock.Timestamp.Value / Hour) + 1L) * Hour;
        SetTimer("hour", TimeSpan.FromHours(1), new UnixNanos(next + 1_000_000_000L), callback: e => EachHour(e.EventTime.Value / Hour * Hour));
    }

    protected override void OnBar(Bar bar)
    {
        if (_legs.TryGetValue(bar.CandleSeries.MarketKey, out (Pool Pool, Leg Leg) found))
        {
            (found.Leg.Close, found.Leg.Volume, found.Leg.At) = (bar.Close.Value, bar.Volume.Value, bar.EventTime.Value);
        }
    }

    private void EachHour(long hour)
    {
        for (int i = 0; i < _pools.Length; i++)
        {
            Pool pool = _pools[i];
            if (OnSpot && hour == _from - Hour)
            {
                Send(pool.Spot, OrderSide.Buy, Config.StartCoins[i]);
            }

            if (hour % Day == 0L && hour - pool.Spot.At <= Fresh)
            {
                pool.Trend.Add(pool.Spot.Close);
            }

            if (hour < _from || Config.Wait == WaitingPlace.Coin)
            {
                continue;
            }

            if ((hour - (Config.DelayHours * Hour)) % Day == 0L && pool.Trend.In is { } up)
            {
                pool.Out = !up;
            }

            if (pool.Out is not { } waiting)
            {
                continue;
            }

            if (OnSpot)
            {
                Swap(pool, waiting, hour);
            }
            else
            {
                Hedge(pool, waiting, hour);
            }
        }
    }

    /// <summary>
    /// Brings the shorts of one coin to what they should be: none while in, and while out one contract for the dollar
    /// value of all the coins.
    /// </summary>
    private void Hedge(Pool pool, bool waiting, long hour)
    {
        Leg? wanted = waiting ? Choose(pool, hour) : null;
        foreach (Leg leg in pool.Shorts)
        {
            if (leg != wanted && leg.Short!.Contracts > 0m)
            {
                Send(leg, OrderSide.Buy, leg.Short.Contracts);
            }
        }

        if (wanted is null)
        {
            if (waiting && hour % Day == 0L)
            {
                Log.LogWarning("{Coin}: the trend is down and no future can be sold. The coin is held without a hedge, and this is tried every hour.", pool.Code);
            }

            return;
        }

        if (!Tradable(wanted, hour))
        {
            return;
        }

        decimal coins = Balance(pool.Coin) + pool.Shorts.Sum(l => l.Short!.Contracts == 0m ? 0m : l.Short.Open(l.Close));
        decimal change = wanted.Short!.Change(coins, wanted.Close, Config.Cushion, Config.Band);
        if (change != 0m)
        {
            Send(wanted, change > 0m ? OrderSide.Sell : OrderSide.Buy, Math.Abs(change));
        }
    }

    /// <summary>
    /// The future to be short: the one already sold until the day it is delivered, then the one whose premium is best per
    /// year. Futures with few days left come last, because the fee eats their premium, but one of them is better than none.
    /// If there is nothing to switch to, the old one is kept until two hours before its delivery.
    /// </summary>
    private Leg? Choose(Pool pool, long hour)
    {
        long due = hour - (Config.DelayHours * Hour) + BeforeDelivery;
        Leg? held = pool.Shorts.Where(l => l.Short!.Contracts > 0m && l.Delivery > due).MaxBy(l => l.Short!.Contracts);
        if (held is not null)
        {
            return held;
        }

        Leg[] open = [.. pool.Shorts.Where(l => l.Delivery - hour >= 2L * Day && Tradable(l, hour))];
        return open.Where(l => l.Delivery - hour >= Config.MinDays * Day).MaxBy(l => YearlyPremium(l, pool.Spot.Close, hour))
            ?? open.LastOrDefault()
            ?? pool.Shorts.Find(l => l.Short!.Contracts > 0m && l.Delivery - hour > 2L * Hour);
    }

    private static decimal YearlyPremium(Leg leg, decimal spot, long hour) =>
        leg.Delivery == long.MaxValue ? 0m : ((leg.Close / spot) - 1m) / (leg.Delivery - hour) * 365m * Day;

    private static bool Tradable(Leg leg, long hour) => leg.Close > 0m && leg.Volume > 0m && hour - leg.At <= Fresh;

    /// <summary>The control that waits in USDT: sell all coins, or spend all the money.</summary>
    private void Swap(Pool pool, bool waiting, long hour)
    {
        if (!Tradable(pool.Spot, hour))
        {
            return;
        }

        decimal amount = waiting ? pool.Coins : pool.Cash * (1m - Config.CashCushion) / pool.Spot.Close;
        decimal whole = pool.Coins + (pool.Cash / pool.Spot.Close);
        if (amount > Config.Band * whole)
        {
            decimal step = pool.Spot.Instrument!.SizeIncrement.Value;
            Send(pool.Spot, waiting ? OrderSide.Sell : OrderSide.Buy, Math.Floor(amount / step) * step);
        }
    }

    /// <summary>Sends at most one order per market. One that still waits for its open is left alone if it goes the right way.</summary>
    private void Send(Leg leg, OrderSide side, decimal amount)
    {
        if (leg.Order is { IsClosed: false } working)
        {
            if (working.Side == side)
            {
                return;
            }

            CancelOrder(working);
        }

        Quantity quantity = leg.Instrument!.MakeQuantity(amount);
        if (!quantity.IsZero)
        {
            leg.Order = OrderFactory.MarketToLimit(leg.Market, side, quantity, TimeInForce.AtTheOpen, reduceOnly: leg.Short is not null && side == OrderSide.Buy);
            SubmitOrder(leg.Order);
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!_legs.TryGetValue(e.MarketKey, out (Pool Pool, Leg Leg) found))
        {
            return;
        }

        (Pool pool, Leg leg) = found;
        decimal amount = e.LastQty.Value;
        if (leg.Short is { } book)
        {
            if (e.OrderSide == OrderSide.Buy)
            {
                book.BuyBack(Math.Min(amount, book.Contracts));
            }
            else
            {
                book.Sell(amount, e.LastPx.Value);
                Log.LogInformation("{Coin}: {Dollars} dollars on the ticket of {Market} at {Price}", pool.Code, book.Dollars, leg.Market, e.LastPx);
            }

            return;
        }

        decimal sign = e.OrderSide == OrderSide.Buy ? 1m : -1m;
        pool.Coins += sign * amount;
        if (e.EventTime.Value > _from)
        {
            pool.Cash -= (sign * amount * e.LastPx.Value) + e.Commission.Amount;
        }
    }

    protected override void OnStop()
    {
        // The hedge stays on: it needs no watching until delivery, and closing it would turn dollars back into coins.
        foreach ((_, Leg leg) in _legs.Values)
        {
            if (leg.Order is { IsClosed: false } working)
            {
                CancelOrder(working);
            }
        }
    }

    private decimal Balance(Currency currency) => Portfolio.Account(_venue)?.BalanceTotal(currency)?.Amount ?? 0m;

    protected override IDictionary<string, byte[]> OnSave()
    {
        Dictionary<string, byte[]> state = new(StringComparer.Ordinal);
        foreach (Pool pool in _pools)
        {
            IEnumerable<string> legs = pool.Shorts.Prepend(pool.Spot).Select(l => string.Join(';', l.Market, Text(l.Short?.Face ?? 0m), Text(l.Short?.Contracts ?? 0m),
                Text(l.Short?.SoldFor ?? 0m), Text(l.Close), Text(l.Volume), Text(l.At), l.Order?.ClientOrderId.Value ?? ""));
            state[pool.Code] = Encoding.UTF8.GetBytes(string.Join('|', [pool.Out?.ToString() ?? "", Text(pool.Coins), Text(pool.Cash), pool.Trend.Save(), .. legs]));
        }

        return state;
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        foreach (Pool pool in _pools)
        {
            if (!state.TryGetValue(pool.Code, out byte[]? saved))
            {
                continue;
            }

            string[] f = Encoding.UTF8.GetString(saved).Split('|');
            pool.Out = f[0].Length == 0 ? null : bool.Parse(f[0]);
            (pool.Coins, pool.Cash) = (Number(f[1]), Number(f[2]));
            pool.Trend.Load(f[3]);
            foreach (string[] l in f.Skip(4).Select(text => text.Split(';')))
            {
                MarketKey market = MarketKey.Parse(l[0]);
                Leg leg = market == pool.Spot.Market ? pool.Spot : pool.AddShort(market, Number(l[1]));
                leg.Short?.Load(Number(l[2]), Number(l[3]));
                (leg.Close, leg.Volume, leg.At) = (Number(l[4]), Number(l[5]), long.Parse(l[6], CultureInfo.InvariantCulture));
                leg.Order = l[7].Length == 0 ? null : Cache.Order(new ClientOrderId(l[7]));
            }
        }
    }

    private static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static void Require(bool holds, string name, string range)
    {
        if (!holds)
        {
            throw new ArgumentOutOfRangeException(name, $"{name} must be {range}.");
        }
    }

    /// <summary>One coin: its trend, its spot market and its futures. Its coins secure nothing but its own hedge.</summary>
    private sealed class Pool(string code, Leg spot, TrendRule trend)
    {
        public string Code { get; } = code;

        public Leg Spot { get; } = spot;

        public TrendRule Trend { get; } = trend;

        /// <summary>By delivery, the next one first.</summary>
        public List<Leg> Shorts { get; } = [];

        public Currency Coin { get; set; } = Currencies.USD;

        /// <summary>The standing answer of the trend rule. Null before the first one.</summary>
        public bool? Out { get; set; }

        /// <summary>Coins and USDT of the <see cref="WaitingPlace.Usdt"/> control.</summary>
        public decimal Coins { get; set; }

        public decimal Cash { get; set; }

        public Leg AddShort(MarketKey market, decimal face)
        {
            Leg leg = new(market) { Short = new ShortBook(face) };
            Shorts.Add(leg);
            return leg;
        }
    }

    /// <summary>One market: its last candle, its working order and, for a future, what is sold.</summary>
    private sealed class Leg(MarketKey market)
    {
        public MarketKey Market { get; } = market;

        public Instrument? Instrument { get; set; }

        public ShortBook? Short { get; init; }

        public long Delivery { get; set; }

        public Order? Order { get; set; }

        public decimal Close { get; set; }

        public decimal Volume { get; set; }

        public long At { get; set; } = -1;
    }
}
