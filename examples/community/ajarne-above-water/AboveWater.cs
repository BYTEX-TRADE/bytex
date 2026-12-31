using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Ajarne;

public sealed class AboveWaterPlugin : IPlugin
{
    public string Id => "ajarne.above-water";

    public string Version => "5.1.0";

    public void Register(IPluginRegistry registry)
    {
        // Nothing to register: the engine's bytex.importable provider finds the strategy by its name.
    }
}

public sealed record AboveWaterConfig : StrategyConfig
{
    /// <summary>Daily candles, one series for every perpetual that is ever on a list, all on one venue.</summary>
    public required IReadOnlyList<CandleSeries> Candles { get; init; }

    /// <summary>The coins to rank in each month, as "2023-01" and the codes with a space between them.</summary>
    public required IReadOnlyDictionary<string, string> Lists { get; init; }

    /// <summary>Announced contract settlements. Exit on the last scheduled rebalance before trading stops.</summary>
    public IReadOnlyDictionary<string, UnixNanos> Settlements { get; init; } = new Dictionary<string, UnixNanos>();

    /// <summary>Bitcoin's series among the candles. The trend rule sets targets to zero at or below the average.</summary>
    public required CandleSeries Bitcoin { get; init; }

    /// <summary>Daily closes in bitcoin's average, the newest included. 0 trades whatever bitcoin does.</summary>
    public int TrendDays { get; init; } = 100;

    /// <summary>Days in the high that a price is compared with. A coin needs as many candles in a row to be ranked.</summary>
    public int HighDays { get; init; } = 60;

    /// <summary>Daily returns in the volatility that sizes a coin, the calmer the larger. 0 makes them all the same size.</summary>
    public int VolatilityDays { get; init; } = 30;

    /// <summary>How many daily books are averaged into the one that is held.</summary>
    public int Books { get; init; } = 7;

    /// <summary>Consecutive days above the trend needed for full exposure. A failed gate requests an exit.</summary>
    public int RampDays { get; init; } = 1;

    /// <summary>Bias price-to-high toward the previous daily ranking to discourage marginal reversals.</summary>
    public decimal Retention { get; init; }

    /// <summary>The share of the account that is long, and the share that is short.</summary>
    public decimal Leg { get; init; } = 0.5m;

    /// <summary>
    /// Coins held long on top of the book while bitcoin is above its trend, as a share of the account each ("BTC": 0.125).
    /// They take the same exposure ramp and leave when the trend fails. Each needs a daily series among the candles.
    /// </summary>
    public IReadOnlyDictionary<string, decimal> Riders { get; init; } = new Dictionary<string, decimal>();

    /// <summary>
    /// The largest target in a coin, as a share of its average daily trading value over the last 30 daily candles (volume times
    /// close). A holding above it is cut back at the next decision, however small the change. Prices move between decisions, so
    /// set it below the share that a holding should never exceed. 0 removes the cap.
    /// </summary>
    public decimal DailyVolumeShare { get; init; }

    /// <summary>A holding that is off by less than this share of the account is left as it is.</summary>
    public decimal Band { get; init; } = 0.005m;

    /// <summary>
    /// The hour (UTC) until which a full exit, or a cut back to the volume cap, is quoted again every hour. 3 to 23. Any other
    /// adjustment stops at 03:00.
    /// </summary>
    public int ExitHour { get; init; } = 7;

    /// <summary>First-hour price move against the target, as a fraction of the midnight price. Zero disables the override.</summary>
    public decimal AdverseMove { get; init; }

    /// <summary>Use this narrower band after an adverse move. Zero permits all changes at that point.</summary>
    public decimal AdverseBand { get; init; }

    /// <summary>For sensitivity testing, infer a price grid from 30 completed daily bars.</summary>
    public bool TrailingGrid { get; init; }
}

/// <summary>
/// Owns the coins that trade close to their highest price of the last 60 days, where hardly anybody is left who waits to get
/// out without a loss, and shorts the ones far below theirs, as much of the one as of the other. Riders, such as bitcoin and
/// ether, are held long beside them. It does so only while bitcoin is above its average of the last 100 days. A rider gets
/// hourly candles only in the months of the lists (Hours.cs), so it has to be on every list to be traded all the time.
/// </summary>
/// <remarks>
/// For backtests. It keeps its candles and books in memory only, so it is not ready to be restarted on a live account.
/// </remarks>
public sealed class AboveWater : Strategy<AboveWaterConfig>
{
    private readonly OrderedDictionary<MarketKey, Coin> _coins = [];
    private readonly List<(Order Order, UnixNanos Stop)> _working = [];
    private readonly Queue<Dictionary<Coin, decimal>> _books = new();
    private int _daysAbove;
    private UnixNanos? _completed;

    public AboveWater(AboveWaterConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(config.TrendDays);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.HighDays, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(config.VolatilityDays);
        ArgumentOutOfRangeException.ThrowIfEqual(config.VolatilityDays, 1); // one return has no spread
        ArgumentOutOfRangeException.ThrowIfLessThan(config.Books, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.RampDays, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(config.Retention);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.Retention, 1m);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.Leg);
        ArgumentOutOfRangeException.ThrowIfNegative(config.Band);
        ArgumentOutOfRangeException.ThrowIfNegative(config.AdverseMove);
        ArgumentOutOfRangeException.ThrowIfNegative(config.AdverseBand);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.AdverseBand, config.Band);
        ArgumentOutOfRangeException.ThrowIfNegative(config.DailyVolumeShare);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.ExitHour, 3);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.ExitHour, 23);
        if (config.Riders.Values.Any(r => r < 0m))
        {
            throw new ArgumentException("A rider is a long holding: its share cannot be negative.", nameof(config));
        }
        if (!config.Candles.Contains(config.Bitcoin))
        {
            throw new ArgumentException("Bitcoin's candles have to be among the others.", nameof(config));
        }

        if (config.Candles.Any(c => c.Spec.IntervalNanos != UnixNanos.NanosPerDay) ||
            config.Candles.Select(c => c.MarketKey).Distinct().Count() != config.Candles.Count)
        {
            throw new ArgumentException("Supply exactly one daily series per market.", nameof(config));
        }

        if (config.Candles.Select(c => c.MarketKey.Venue).Distinct().Count() > 1)
        {
            throw new ArgumentException("Every perpetual has to trade on the same venue: one account carries them all.", nameof(config));
        }
    }

    protected override void OnStart()
    {
        Dictionary<string, HashSet<string>> lists = Config.Lists.ToDictionary(l => l.Key, l => l.Value.Split(' ').ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        int days = Math.Max(Config.TrendDays, Math.Max(Config.HighDays, Config.VolatilityDays + 1));
        foreach (CandleSeries candles in Config.Candles)
        {
            Instrument market = Cache.Instrument(candles.MarketKey) ?? throw new InvalidOperationException($"No instrument for {candles.MarketKey}.");
            _coins[market.Id] = new Coin(market, [.. lists.Where(l => l.Value.Contains(market.BaseCurrency!.Code)).Select(l => l.Key)], days);
            SubscribeBars(candles);
            SubscribeBars(CandleSeries.Parse(candles.ToString().Replace("/day/1/", "/hour/1/", StringComparison.Ordinal)));
        }

        if (lists.Values.SelectMany(l => l).Concat(Config.Riders.Keys).Except(_coins.Values.Select(c => c.Market.BaseCurrency!.Code)).FirstOrDefault() is { } missing)
        {
            throw new InvalidOperationException($"{missing} is on a list or rides along, and there are no candles for it.");
        }

        // Timers fire before tied candles. Check the completed callbacks one second later.
        UnixNanos day = Clock.Timestamp.FloorTo(UnixNanos.NanosPerDay);
        UnixNanos first = day.AddNanos(UnixNanos.NanosPerHour + UnixNanos.NanosPerSecond);
        for (int i = 0; i < Config.ExitHour; i++)
        {
            SetTimer($"hour-{i + 1}", TimeSpan.FromDays(1), first.AddNanos(i * UnixNanos.NanosPerHour), callback: _ => CheckBoundary());
        }
    }

    private void CheckBoundary()
    {
        UnixNanos boundary = Clock.Timestamp.FloorTo(UnixNanos.NanosPerHour);
        if (_completed == boundary)
        {
            return;
        }

        UnixNanos midnight = boundary.FloorTo(UnixNanos.NanosPerDay);
        if (Config.Lists.ContainsKey(midnight.ToDateTimeOffset().ToString("yyyy-MM", CultureInfo.InvariantCulture)))
        {
            if (boundary <= midnight.AddNanos(7 * UnixNanos.NanosPerHour))
            {
                throw new InvalidOperationException($"Missing BTC clock bar at {boundary}.");
            }

            // Later in the day only exits and cuts are still working. Without the clock none can be quoted again: withdraw them.
            foreach ((Order order, _) in _working)
            {
                if (!order.IsClosed)
                {
                    CancelOrder(order);
                }
            }

            _working.Clear();
            return;
        }

        // Before the first active month we have daily observations only. Warm up the trend and books.
        if (boundary == midnight.AddNanos(UnixNanos.NanosPerHour))
        {
            Decide(midnight);
        }
    }

    protected override void OnStop() => CancelAllOrdersAllInstruments();

    protected override void OnBar(Bar bar)
    {
        Coin coin = _coins[bar.CandleSeries.MarketKey];
        if (bar.CandleSeries.Spec.IntervalNanos != UnixNanos.NanosPerHour)
        {
            coin.See(bar);
            return;
        }

        coin.Hour = bar;
        UnixNanos midnight = bar.EventTime.FloorTo(UnixNanos.NanosPerDay);
        long elapsed = bar.EventTime.Value - midnight.Value;
        if (elapsed < UnixNanos.NanosPerHour || elapsed > Config.ExitHour * UnixNanos.NanosPerHour)
        {
            return;
        }

        // BTC must be last among tied hourly feeds in backtest.json. Any subsequent hourly bar
        // at the same timestamp would give a newly submitted order access to an earlier interval.
        if (_completed == bar.EventTime || bar.EventTime != Clock.Timestamp)
        {
            throw new InvalidOperationException("Expected timely hourly data with BTC last.");
        }

        if (bar.CandleSeries.MarketKey != Config.Bitcoin.MarketKey)
        {
            return;
        }

        _completed = bar.EventTime;
        if (elapsed == UnixNanos.NanosPerHour)
        {
            Decide(midnight);
        }
        else
        {
            Refresh(bar.EventTime, midnight);
        }
    }

    private void Quote(Coin coin, OrderSide side, Quantity size, UnixNanos stop, UnixNanos midnight)
    {
        decimal tick = Config.TrailingGrid && coin.Has(30, midnight) ? coin.PriceGrid() : coin.Market.PriceIncrement.Value;
        decimal units = coin.Hour!.Value.Close.Value / tick;
        decimal price = tick * (side == OrderSide.Buy ? decimal.Ceiling(units) - 1m : decimal.Floor(units) + 1m);
        if (price > 0m)
        {
            Order order = OrderFactory.Limit(coin.Market.Id, side, size, coin.Market.MakePrice(price), postOnly: true);
            SubmitOrder(order);
            _working.Add((order, stop));
        }
    }

    // Synchronous cancellation is required. Never submit the unfilled quantity twice.
    private void Refresh(UnixNanos now, UnixNanos midnight)
    {
        var previous = _working.ToArray();
        _working.Clear();
        foreach ((Order order, UnixNanos stop) in previous)
        {
            if (order.IsClosed)
            {
                continue;
            }

            CancelOrder(order);
            if (order.Status != OrderStatus.Canceled)
            {
                throw new InvalidOperationException("Expected synchronous cancellation.");
            }

            Coin coin = _coins[order.MarketKey];
            decimal left = order.Quantity.Value - order.FilledQuantity.Value;
            if (now < stop && left > 0m && coin.Hour?.EventTime == now)
            {
                Quote(coin, order.Side, coin.Market.MakeQuantity(left), stop, midnight);
            }
        }
    }

    // Everything starts from what is really held, so an order that was refused or filled in part is made good the next day.
    private void Decide(UnixNanos midnight)
    {
        CancelAllOrdersAllInstruments();
        _books.Enqueue(Book(midnight));
        if (_books.Count > Config.Books)
        {
            _books.Dequeue();
        }

        Coin bitcoin = _coins[Config.Bitcoin.MarketKey];
        bool rising = Config.TrendDays == 0 || (bitcoin.Has(Config.TrendDays, midnight) && bitcoin.Price > bitcoin.Average(Config.TrendDays));
        if (!rising)
        {
            _daysAbove = 0;
        }
        else if (_daysAbove < Config.RampDays)
        {
            _daysAbove++;
        }

        decimal exposure = (decimal)_daysAbove / Config.RampDays;
        decimal account = Account();
        List<(Coin Coin, decimal Held, decimal Change, bool Patient)> changes = [];
        foreach (Coin coin in _coins.Values)
        {
            // A missing price is not an executable quote. Keep the exposure visible until a fresh bar arrives.
            if (coin.Hour is not { } latest || latest.EventTime != midnight.AddNanos(UnixNanos.NanosPerHour))
            {
                continue;
            }

            // Flatten one trading day ahead of the normal settlement exclusion. Keep other ranks unchanged.
            bool canCarry = !Config.Settlements.TryGetValue(coin.Market.BaseCurrency!.Code, out var end) ||
                midnight.AddNanos(2 * UnixNanos.NanosPerDay + 7 * UnixNanos.NanosPerHour) < end;
            decimal rider = Config.Riders.GetValueOrDefault(coin.Market.BaseCurrency!.Code);
            decimal share = rising && canCarry && coin.Has(1, midnight)
                ? ((_books.Sum(b => b.GetValueOrDefault(coin)) / Config.Books) + rider) * exposure
                : 0m;
            // The cap shrinks a target and never turns it into an exit.
            decimal most = share != 0m ? Config.DailyVolumeShare * coin.Turnover(30) : 0m;
            if (most > 0m && Math.Abs(share) > most / account)
            {
                share = Math.Sign(share) * (most / account);
            }

            decimal held = Portfolio.NetPosition(coin.Market.Id);
            if (share == 0m && held == 0m)
            {
                continue;
            }

            decimal change = (share * account / latest.Close.Value) - held;
            // A holding that has outgrown the cap is cut back without waiting for the band.
            bool cut = most > 0m && Math.Abs(held) * latest.Close.Value > most && Math.Abs(held + change) < Math.Abs(held);
            // A nonzero share guarantees a completed daily bar. The first hourly bar has just closed.
            if (share == 0m || cut || Math.Abs(change) * latest.Close.Value >=
                RebalanceBand(Config, share, coin.Price, latest.Close.Value) * account)
            {
                changes.Add((coin, held, change, share == 0m || cut));
            }
        }

        // Whatever makes a holding smaller goes first: it frees the margin that the rest needs.
        foreach ((Coin coin, _, decimal change, bool patient) in changes.OrderBy(c => Math.Abs(c.Held + c.Change) > Math.Abs(c.Held)))
        {
            Quantity size = coin.Market.MakeQuantity(Math.Abs(change));
            if (size >= (coin.Market.MinQuantity ?? coin.Market.SizeIncrement))
            {
                OrderSide side = change > 0m ? OrderSide.Buy : OrderSide.Sell;
                // Allow two trading hours for an adjustment. An exit or a cut keeps working until ExitHour.
                UnixNanos stop = midnight.AddNanos((patient ? Config.ExitHour : 3) * UnixNanos.NanosPerHour);
                Quote(coin, side, size, stop, midnight);
            }
        }
    }

    // Use the target side, even if a reversal means the current position has the opposite sign.
    public static decimal RebalanceBand(AboveWaterConfig config, decimal target, decimal midnightPrice, decimal firstClose)
    {
        decimal adverse = Math.Sign(target) * (midnightPrice - firstClose);
        return config.AdverseMove > 0m && target != 0m && adverse >= config.AdverseMove * midnightPrice
            ? config.AdverseBand
            : config.Band;
    }

    // A name that will settle before the following order window cannot be carried another day.
    private bool Eligible(Coin coin, UnixNanos midnight) =>
        !Config.Settlements.TryGetValue(coin.Market.BaseCurrency!.Code, out var end) ||
        midnight.AddNanos(UnixNanos.NanosPerDay + 3 * UnixNanos.NanosPerHour) < end;

    /// <summary>One day's book: the share of the account for every coin on the month's list, below zero for a short.</summary>
    private Dictionary<Coin, decimal> Book(UnixNanos midnight)
    {
        string month = midnight.ToDateTimeOffset().ToString("yyyy-MM", CultureInfo.InvariantCulture);
        int days = Math.Max(Config.HighDays, Config.VolatilityDays + 1);
        Coin[] ranked = [.. _coins.Values.Where(c => c.Months.Contains(month) && Eligible(c, midnight) && c.Has(days, midnight)).OrderBy(c => c.Price / c.High(Config.HighDays))];
        // Book() runs before today's allocation enters the queue, even when the BTC trend gate is closed.
        // Ties preserve the unadjusted price-to-high ordering.
        if (Config.Retention > 0m && _books.Count > 0)
        {
            Dictionary<Coin, decimal> previous = _books.Last();
            ranked = [.. ranked.OrderBy(c => decimal.Round(
                c.Price / c.High(Config.HighDays) + Config.Retention * Math.Sign(previous.GetValueOrDefault(c)), 12))];
        }

        int half = ranked.Length / 2; // of an odd number, the coin in the middle is left out
        Dictionary<Coin, decimal> book = [];
        foreach ((Coin[] leg, decimal share) in ((Coin[], decimal)[])[(ranked[..half], -Config.Leg), (ranked[^half..], Config.Leg)])
        {
            decimal[] sizes = [.. leg.Select(c => Config.VolatilityDays == 0 ? 1m : c.Calmness(Config.VolatilityDays))];
            decimal[] weights = NormalizeLeg(sizes, share);
            if (weights.Length == 0)
            {
                return []; // No risk weights on one side. Omit both sides of today's book.
            }

            for (int i = 0; i < leg.Length; i++)
            {
                book[leg[i]] = weights[i];
            }
        }

        return book;
    }

    /// <summary>Scale inverse volatility weights to the leg budget. An empty result invalidates the daily pair.</summary>
    public static decimal[] NormalizeLeg(decimal[] sizes, decimal share)
    {
        ArgumentNullException.ThrowIfNull(sizes);
        decimal all = sizes.Sum();
        return all > 0m ? [.. sizes.Select(size => decimal.Round(share * size / all, 6))] : [];
    }

    private decimal Account()
    {
        Instrument market = _coins[Config.Bitcoin.MarketKey].Market;
        decimal balance = Portfolio.Account(market.Venue)?.BalanceTotal(market.SettlementCurrency)?.Amount ?? throw new InvalidOperationException($"No {market.SettlementCurrency} account at {market.Venue}.");
        return balance + (Portfolio.UnrealizedPnls(market.Venue).TryGetValue(market.SettlementCurrency, out Money open) ? open.Amount : 0m);
    }

    private sealed class Coin(Instrument market, HashSet<string> months, int days)
    {
        private readonly List<Bar> _candles = new(days); // one for each of the last days, the newest last

        public Instrument Market { get; } = market;

        public HashSet<string> Months { get; } = months;

        public Bar? Hour { get; set; }

        public decimal Price => _candles[^1].Close.Value;

        public void See(Bar bar)
        {
            if (_candles.Count > 0 && bar.EventTime.Value - _candles[^1].EventTime.Value > UnixNanos.NanosPerDay)
            {
                _candles.Clear(); // a contract that comes back, perhaps as another coin, has to earn its days again
            }

            if (_candles.Count == days)
            {
                _candles.RemoveAt(0);
            }

            _candles.Add(bar);
        }

        /// <summary>Whether there were that many candles in a row up to this midnight.</summary>
        public bool Has(int count, UnixNanos midnight) => _candles.Count >= count && _candles[^1].EventTime == midnight;

        // Infer a price interval from the greatest common divisor of observed daily prices.
        // This is a sensitivity proxy, not a reconstruction of historical exchange rules.
        public decimal PriceGrid()
        {
            static decimal Gcd(decimal a, decimal b)
            {
                while (b != 0m)
                {
                    (a, b) = (b, a % b);
                }

                return a;
            }

            decimal step = 0m;
            foreach (Bar bar in _candles.TakeLast(30))
            {
                step = Gcd(step, bar.Open.Value);
                step = Gcd(step, bar.High.Value);
                step = Gcd(step, bar.Low.Value);
                step = Gcd(step, bar.Close.Value);
            }

            return Math.Max(Market.PriceIncrement.Value, step);
        }

        public decimal High(int count) => _candles.TakeLast(count).Max(c => c.High.Value);

        public decimal Average(int count) => _candles.TakeLast(count).Average(c => c.Close.Value);

        /// <summary>Average daily trading value in the quote currency, volume times close, over the last daily candles.</summary>
        public decimal Turnover(int count) => _candles.TakeLast(count).Average(c => c.Volume.Value * c.Close.Value);

        /// <summary>One over the standard deviation of the last daily returns.</summary>
        public decimal Calmness(int returns)
        {
            decimal[] closes = [.. _candles.TakeLast(returns + 1).Select(c => c.Close.Value)];
            decimal[] moves = [.. closes.Zip(closes.Skip(1), (before, after) => (after / before) - 1m)];
            decimal mean = moves.Average(), variance = moves.Sum(m => (m - mean) * (m - mean)) / (returns - 1);

            // The only number here that is not a decimal. Its last digit is gone once the shares are rounded.
            decimal deviation = (decimal)Math.Sqrt((double)variance);
            return deviation > 0m ? 1m / deviation : 0m;
        }
    }
}
