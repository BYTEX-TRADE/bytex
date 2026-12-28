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

namespace Tomiyato.SecondOpinion;

public sealed class SecondOpinionPlugin : IPlugin
{
    public string Id => "tomiyato.second-opinion";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}

public sealed record SecondOpinionConfig : StrategyConfig
{
    /// <summary>One hourly candle series per coin. All coins share one venue and one quote currency.</summary>
    public required IReadOnlyList<CandleSeries> CandleSeries { get; init; }

    /// <summary>How many days back each trend looks. A trend is up when today's close is above the close that many days ago.</summary>
    public IReadOnlyList<int> LookbackDays { get; init; } = [10, 20, 40, 80];

    /// <summary>Ask the coin's own trends.</summary>
    public bool AskOwn { get; init; } = true;

    /// <summary>Ask the trends of all the other coins.</summary>
    public bool AskOthers { get; init; } = true;

    /// <summary>How many daily returns describe a coin's volatility.</summary>
    public int VolatilityDays { get; init; } = 30;

    /// <summary>A coin that moves more than this in a normal day gets a proportionally smaller position.</summary>
    public decimal CalmDayPercent { get; init; } = 2m;

    /// <summary>The largest position, in percent of the account.</summary>
    public decimal CapPercent { get; init; } = 12m;

    /// <summary>The distance from the entry to the stop, in normal days. Zero trades without a stop.</summary>
    public decimal StopDays { get; init; } = 4m;
}

/// <summary>
/// Holds a coin while most of its own trends are up and most of the other coins' trends are up too. Decides once a day
/// on the last hourly close before midnight UTC. Long only.
/// </summary>
public sealed class SecondOpinion : Strategy<SecondOpinionConfig>
{
    private readonly List<Coin> _coins = [];
    private long _day = -1;
    private long _decided = -1;

    public SecondOpinion(SecondOpinionConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.CandleSeries.Count, 2, nameof(config.CandleSeries));
        ArgumentOutOfRangeException.ThrowIfZero(config.LookbackDays.Count, nameof(config.LookbackDays));
        ArgumentOutOfRangeException.ThrowIfLessThan(config.LookbackDays.Min(), 1, nameof(config.LookbackDays));
        ArgumentOutOfRangeException.ThrowIfLessThan(config.VolatilityDays, 2);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.CalmDayPercent);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.CapPercent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.CapPercent * config.CandleSeries.Count, 99m, nameof(config.CapPercent));
        ArgumentOutOfRangeException.ThrowIfNegative(config.StopDays);
        if (!config.AskOwn && !config.AskOthers)
        {
            throw new ArgumentException("At least one of AskOwn and AskOthers must be set.", nameof(config));
        }
    }

    protected override void OnStart()
    {
        foreach (CandleSeries series in Config.CandleSeries)
        {
            if (Cache.Instrument(series.MarketKey) is not { } instrument)
            {
                Log.LogError("Instrument {MarketKey} not found. The strategy stays idle.", series.MarketKey);
                _coins.Clear();
                return;
            }

            _coins.Add(new Coin(instrument));
        }

        foreach (CandleSeries series in Config.CandleSeries)
        {
            SubscribeBars(series);
        }
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision || _coins.Find(c => c.Key == bar.CandleSeries.MarketKey) is not { } coin)
        {
            return;
        }

        // A bar is stamped at its close, so the one stamped midnight still belongs to the day before.
        long day = (bar.EventTime.Value - 1) / UnixNanos.NanosPerDay;
        if (day > _day)
        {
            // An exchange outage can swallow the last bars of a day. Decide late then, rather than never.
            DecideOnce();
            _day = day;
        }

        coin.Closes[day] = bar.Close.Value;
        coin.Last = bar.Close.Value;
        coin.Seen = bar.EventTime.Value;

        // The coins' midnight bars arrive one after another. The day is complete once every coin that traded has sent its own.
        if (bar.EventTime.Value % UnixNanos.NanosPerDay == 0
            && _coins.TrueForAll(c => !c.Closes.ContainsKey(day) || c.Seen == bar.EventTime.Value))
        {
            DecideOnce();
        }
    }

    protected override void OnPositionOpened(PositionOpened e) => Protect(e.MarketKey, e.Quantity.Value);

    protected override void OnPositionChanged(PositionChanged e) => Protect(e.MarketKey, e.Quantity.Value);

    protected override void OnPositionClosed(PositionClosed e)
    {
        CancelAllOrders(e.MarketKey);
        if (Find(e.MarketKey) is { } coin)
        {
            coin.Protected = 0m;
        }
    }

    protected override void OnOrderRejected(OrderRejected e) => Refused(e.ClientOrderId, e.Reason);

    protected override void OnOrderDenied(OrderDenied e) => Refused(e.ClientOrderId, e.Reason);

    protected override void OnStop()
    {
        foreach (Coin coin in _coins)
        {
            CancelAllOrders(coin.Key);
            CloseAllPositions(coin.Key);
        }
    }

    protected override void OnReset()
    {
        base.OnReset();
        _coins.Clear();
        _day = _decided = -1;
    }

    private Coin? Find(MarketKey key) => _coins.Find(c => c.Key == key);

    private void DecideOnce()
    {
        if (_day > _decided)
        {
            _decided = _day;
            Decide(_day);
        }
    }

    private void Decide(long day)
    {
        List<Coin> asked = _coins.FindAll(c => c.Ask(day, Config.LookbackDays));
        int allUp = asked.Sum(c => c.Up);
        int trends = Config.LookbackDays.Count;
        foreach (Coin coin in _coins)
        {
            bool own = coin.Up * 2 > trends;
            bool others = (allUp - coin.Up) * 2 > (asked.Count - 1) * trends;
            coin.Wanted = asked.Contains(coin) && (own || !Config.AskOwn) && (others || !Config.AskOthers);
            if (coin.Wanted)
            {
                continue;
            }

            coin.Taken = false;
            if (!Portfolio.IsFlat(coin.Key))
            {
                CancelAllOrders(coin.Key);
                CloseAllPositions(coin.Key);
            }
        }

        decimal account = Worth();
        foreach (Coin coin in _coins)
        {
            // One entry for each time the signal goes on: after a stop the coin waits until it has gone off again.
            if (coin.Wanted && !coin.Taken && Portfolio.IsFlat(coin.Key))
            {
                Enter(coin, account, coin.Volatility(day, Config.VolatilityDays));
            }

            coin.Forget(day - Math.Max(Config.LookbackDays.Max(), Config.VolatilityDays));
        }
    }

    /// <summary>The cash plus every coin held, at its last close.</summary>
    private decimal Worth()
    {
        Instrument first = _coins[0].Instrument;
        decimal cash = Portfolio.Account(first.Id.Venue)?.BalanceTotal(first.QuoteCurrency)?.Amount ?? 0m;
        return cash + _coins.Sum(c => Portfolio.NetPosition(c.Key) * c.Last);
    }

    private void Enter(Coin coin, decimal account, decimal? volatility)
    {
        if (volatility is not > 0m)
        {
            return;
        }

        decimal calm = Math.Min(1m, Config.CalmDayPercent / 100m / volatility.Value);
        Quantity quantity = coin.Instrument.MakeQuantity(account * Config.CapPercent / 100m * calm / coin.Last);
        if (quantity.IsZero || quantity < (coin.Instrument.MinQuantity ?? quantity))
        {
            return;
        }

        coin.Taken = true;
        coin.StopDistance = Config.StopDays * volatility.Value;
        SubmitOrder(OrderFactory.Market(coin.Key, OrderSide.Buy, quantity));
    }

    /// <summary>Every part of the entry gets its stop as it fills, so a part-filled position is never unprotected.</summary>
    private void Protect(MarketKey key, decimal quantity)
    {
        if (Find(key) is not { } coin || quantity <= coin.Protected || coin.StopDistance is <= 0m or >= 1m)
        {
            return;
        }

        Quantity added = coin.Instrument.MakeQuantity(quantity - coin.Protected);
        coin.Protected = quantity;
        Price stop = coin.Instrument.MakePrice(coin.Last * (1m - coin.StopDistance));
        SubmitOrder(OrderFactory.StopMarket(key, OrderSide.Sell, added, stop, reduceOnly: true));
    }

    /// <summary>A stop the venue refuses leaves the position unguarded, so the position leaves at the market.</summary>
    private void Refused(ClientOrderId id, string reason)
    {
        Log.LogWarning("Order {Id} refused: {Reason}", id, reason);
        if (Cache.Order(id) is { Type: OrderType.StopMarket } stop && !Portfolio.IsFlat(stop.MarketKey))
        {
            CancelAllOrders(stop.MarketKey);
            CloseAllPositions(stop.MarketKey);
        }
    }

    private sealed class Coin(Instrument instrument)
    {
        public Instrument Instrument { get; } = instrument;

        public MarketKey Key => Instrument.Id;

        /// <summary>The last close of each UTC day, by days since 1970.</summary>
        public Dictionary<long, decimal> Closes { get; } = [];

        public decimal Last { get; set; }

        public long Seen { get; set; }

        /// <summary>How many of the coin's trends are up.</summary>
        public int Up { get; private set; }

        public bool Wanted { get; set; }

        public bool Taken { get; set; }

        public decimal StopDistance { get; set; }

        public decimal Protected { get; set; }

        /// <summary>Counts the trends that are up. False when a close is missing, and then the coin has no say.</summary>
        public bool Ask(long day, IReadOnlyList<int> lookbacks)
        {
            Up = 0;
            if (!Closes.TryGetValue(day, out decimal now))
            {
                return false;
            }

            int up = 0;
            foreach (int back in lookbacks)
            {
                if (!Closes.TryGetValue(day - back, out decimal then))
                {
                    return false;
                }

                up += now > then ? 1 : 0;
            }

            Up = up;
            return true;
        }

        /// <summary>The root mean square of the daily returns, or null when a close is missing.</summary>
        public decimal? Volatility(long day, int days)
        {
            decimal squares = 0m;
            for (long d = day - days + 1; d <= day; d++)
            {
                if (!Closes.TryGetValue(d, out decimal close) || !Closes.TryGetValue(d - 1, out decimal previous))
                {
                    return null;
                }

                decimal change = close / previous - 1m;
                squares += change * change;
            }

            return DecimalMath.Sqrt(squares / days);
        }

        public void Forget(long before)
        {
            foreach (long day in Closes.Keys.Where(d => d < before).ToList())
            {
                Closes.Remove(day);
            }
        }
    }
}
