using System.Text.Json;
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

namespace Penguinpecker.Dejavu;

public sealed record DejavuConfig : StrategyConfig
{
    /// <summary>The exchanges the router may short on. The first one, Binance, also holds the coins, the crowd book and the spare cash.</summary>
    public IReadOnlyList<string> Venues { get; init; } = [Markets.Hub, "BYBIT", "KUCOIN", "HYPERLIQUID"];

    public IReadOnlyList<string> RouterCoins { get; init; } = ["BTC", "ETH", "SOL", "XRP", "DOGE", "BNB", "AVAX", "LINK"];

    /// <summary>Share of equity behind the funding router: the coins it buys plus the margin of its shorts.</summary>
    public decimal RouterShare { get; init; } = 0.8m;

    /// <summary>Share of equity behind the crowd book; its longs plus shorts add up to at most this much.</summary>
    public decimal CrowdShare { get; init; } = 0.2m;

    /// <summary>Yearly funding, measured over seven days, at which a pair is opened, closed, and moved to a better exchange.</summary>
    public double EnterFunding { get; init; } = 0.10;

    public double LeaveFunding { get; init; } = 0.03;

    public double SwitchGain { get; init; } = 0.05;

    /// <summary>Most of the router's pairs that may sit on one exchange.</summary>
    public double VenueCap { get; init; } = 0.5;

    /// <summary>Most of the crowd book one coin may be.</summary>
    public double MaxCoinShare { get; init; } = 0.08;

    /// <summary>A coin that moves this far against the crowd book in a day is closed and left alone for a month. 0 turns it off.</summary>
    public double CollapseMove { get; init; } = 0.30;

    /// <summary>Forecast yearly volatility, in percent, above which the crowd book shrinks. 0 turns it off.</summary>
    public double CalmVolatility { get; init; } = 60;

    /// <summary>Loss from the highest equity seen that closes everything for good.</summary>
    public decimal StopDrawdown { get; init; } = 0.15m;

    /// <summary>The luck test: any number above 0 hands each coin's crowd reading to a random other coin.</summary>
    public int CrowdShuffle { get; init; }
}

/// <summary>
/// Two market-neutral books on one account. The router buys a coin and shorts it on whichever exchange pays shorts the most
/// funding. The crowd book shorts the coins most accounts are long and buys the ones they are not. The size of the second
/// follows how wild the options market and the coins themselves say things are.
/// </summary>
public sealed class Dejavu : Strategy<DejavuConfig>
{
    private const long Slot = Markets.SlotMilliseconds * UnixNanos.NanosPerMillisecond;
    private const int BetaBars = 180;
    private const int VolatilityBars = 21;
    private const decimal MarginPerShort = 2m / 3m;
    private const decimal ReserveShare = 0.02m;
    private const decimal SmallestOrder = 10m;
    private static readonly double Smoothing = Math.Pow(0.5, 1.0 / 2.0); // half of a position's distance to its target is closed in two days
    private static readonly double BarsPerYear = 3 * 365;
    private static readonly Currency[] Dollars = [Currencies.USDT, Currencies.USDC];
    private static readonly MarketKey HubBitcoin = Markets.Perpetual(Markets.Hub, "BTC");

    private readonly Dictionary<MarketKey, SortedList<long, double>> _closes = [];
    private readonly Dictionary<MarketKey, (long Slot, decimal Dollars)> _traded = [];
    private readonly Dictionary<MarketKey, QuoteTick> _quotes = [];
    private readonly Dictionary<MarketKey, SortedList<long, decimal>> _funding = [];
    private readonly Dictionary<string, (long Slot, double Ratio)> _crowd = [];
    private readonly Dictionary<MarketKey, decimal> _targets = [];
    private readonly Queue<MarketKey> _toWatch = new();
    private (long Slot, double Value) _dvol = (long.MinValue, 0);

    // What has to survive a restart.
    private readonly Dictionary<string, double> _weights = [];
    private readonly Dictionary<string, long> _barred = [];
    private readonly Dictionary<string, Pair> _pairs = [];
    private readonly Dictionary<MarketKey, decimal> _routed = [];
    private readonly Dictionary<string, decimal> _crowdSizes = [];
    private decimal _peak;
    private bool _stopped;
    private long _decided = long.MinValue; // the midnight whose decision was taken last
    private IReadOnlyList<Transfer> _transfers = [];

    // Live only: which close was reviewed, and how often what it left unfilled was tried again.
    private long _reviewed = long.MinValue;
    private UnixNanos _lastReview;
    private UnixNanos _lastTry;
    private int _tries;
    private int _waited;
    private int _asked;
    private UnixNanos? _behindSince;

    public Dejavu(DejavuConfig config)
        : base(config)
    {
        if (config.RouterShare < 0m || config.CrowdShare < 0m || config.RouterShare + config.CrowdShare > 1m)
        {
            throw new ArgumentException("The two shares must not be negative or add up to more than 1.", nameof(config));
        }

        if (config.Venues.FirstOrDefault() != Markets.Hub || config.LeaveFunding > config.EnterFunding)
        {
            throw new ArgumentException("Binance must come first among the venues, and a pair cannot be closed above the funding that opens it.", nameof(config));
        }

        foreach (string coin in config.RouterCoins)
        {
            _pairs[coin] = new Pair();
        }
    }

    /// <summary>What the router holds: for each coin the exchange its short is on, or none.</summary>
    public IReadOnlyDictionary<string, string?> Routes => _pairs.ToDictionary(p => p.Key, p => p.Value.At);

    /// <summary>The crowd book as shares of its size; longs are positive.</summary>
    public IReadOnlyDictionary<string, double> CrowdWeights => _weights;

    /// <summary>Whether the 15% stop has closed everything.</summary>
    public bool Stopped => _stopped;

    /// <summary>When it last looked at its positions, for whoever watches it. It should never be much over eight hours ago.</summary>
    public UnixNanos LastReview => _lastReview;

    private static Venue Hub => new(Markets.Hub);

    private bool Live => RunningIn != TradingEnvironment.Backtest;

    // ----- Starting, stopping and remembering -----

    protected override void OnStart()
    {
        // Transfers belong to the thread a run happens on, and this is the first moment of the run.
        Treasury.Reset(_transfers);
        foreach (MarketKey market in Cache.Instruments().Select(i => i.Id).OrderBy(k => k.Value, StringComparer.Ordinal))
        {
            if (Markets.IsReading(market))
            {
                SubscribeBars(Markets.Series(market), Live ? Feed.Client : new ClientId(Markets.Hub));
                continue;
            }

            if (Live)
            {
                _toWatch.Enqueue(market);
            }
            else
            {
                SubscribeQuoteTicks(market);
            }

            if (Markets.IsPerpetual(market))
            {
                _funding[market] = [];
                SubscribeFundingRates(market, Live ? Feed.Client : null);
            }
        }

        if (Live)
        {
            AskForThePast();
            SetTimer("watch", TimeSpan.FromSeconds(1), callback: _ => WatchMore());
            SetTimer("clock", TimeSpan.FromSeconds(15), callback: _ => LookAtTheClock());
        }
        else
        {
            ScheduleNext();
        }
    }

    // Binance hangs up on whoever sends it more than a few requests a second, so prices are asked for two at a time.
    private void WatchMore()
    {
        for (int i = 0; i < 2 && _toWatch.TryDequeue(out MarketKey market); i++)
        {
            SubscribeQuoteTicks(market, PaperExchange.DataClientOf(market));
        }

        if (_toWatch.Count == 0)
        {
            CancelTimer("watch");
        }
    }

    // A backtest has no past before its first day and builds one up. A live node asks for it, and again for what did not come:
    // a coin without a past would look like one that has ended.
    private void AskForThePast()
    {
        UnixNanos now = Clock.Timestamp;
        foreach (MarketKey reading in PastMissing().Append(Markets.Dvol))
        {
            RequestBars(Markets.Series(reading), now.Subtract(TimeSpan.FromDays(reading.Venue.Value == Markets.ClosesVenue ? 61 : 3)), now, null, Feed.Client);
        }

        foreach (MarketKey market in FundingMissing())
        {
            RequestData(DataType.Of<FundingRateUpdate>(new Dictionary<string, string> { ["market"] = market.Value }), now.Subtract(TimeSpan.FromDays(8)), now, null, Feed.Client);
        }
    }

    private MarketKey[] PastMissing() => [.. Cache.Instruments().Select(i => i.Id).OrderBy(k => k.Value, StringComparer.Ordinal).Where(k => k.Venue.Value switch
    {
        Markets.ClosesVenue => !_closes.ContainsKey(Markets.ClosedMarket(k)),
        Markets.CrowdVenue => !_crowd.ContainsKey(k.Symbol.Value[..^4]),
        _ => false,
    })];

    private MarketKey[] FundingMissing() => [.. Config.RouterCoins.SelectMany(c => Config.Venues.Select(v => Markets.Perpetual(v, c)))
        .Where(m => _funding.ContainsKey(m) && WeeklyFunding(m, Clock.Timestamp.Value / Slot) is null)];

    protected override IDictionary<string, byte[]> OnSave() => new Dictionary<string, byte[]>(StringComparer.Ordinal)
    {
        ["book"] = JsonSerializer.SerializeToUtf8Bytes(new Memory(
            _peak, _stopped, _weights, _barred, _pairs, _routed.ToDictionary(r => r.Key.Value, r => r.Value), _crowdSizes, Treasury.Pending, _decided)),
    };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (!state.TryGetValue("book", out byte[]? bytes) || JsonSerializer.Deserialize<Memory>(bytes) is not { } memory)
        {
            return;
        }

        _peak = memory.Peak;
        _stopped = memory.Stopped;
        foreach ((string coin, double weight) in memory.Weights)
        {
            _weights[coin] = weight;
        }

        foreach ((string coin, long until) in memory.Barred)
        {
            _barred[coin] = until;
        }

        foreach ((string coin, Pair pair) in memory.Pairs.Where(p => _pairs.ContainsKey(p.Key)))
        {
            _pairs[coin] = pair;
        }

        foreach ((string market, decimal size) in memory.Routed)
        {
            _routed[MarketKey.Parse(market)] = size;
        }

        foreach ((string coin, decimal size) in memory.CrowdSizes)
        {
            _crowdSizes[coin] = size;
        }

        _transfers = memory.Transfers;
        _decided = memory.Decided;
    }

    // ----- What arrives -----

    protected override void OnQuoteTick(QuoteTick tick) => _quotes[tick.MarketKey] = tick;

    protected override void OnFundingRate(FundingRateUpdate update) => Remember(update);

    protected override void OnBar(Bar bar) => Remember(bar);

    protected override void OnHistoricalData(IData data)
    {
        switch (data)
        {
            case Bar bar:
                Remember(bar);
                break;
            case FundingRateUpdate update:
                Remember(update);
                break;
        }
    }

    private void Remember(FundingRateUpdate update)
    {
        SortedList<long, decimal> paid = _funding[update.MarketKey];
        paid[update.EventTime.Value] = update.Rate;
        while (paid.Keys[0] < update.EventTime.Value - (9 * UnixNanos.NanosPerDay))
        {
            paid.RemoveAt(0);
        }
    }

    private void Remember(Bar bar)
    {
        MarketKey reading = bar.CandleSeries.MarketKey;
        long slot = bar.EventTime.Value / Slot;
        switch (reading.Venue.Value)
        {
            case Markets.OptionsVenue:
                _dvol = slot >= _dvol.Slot ? (slot, (double)bar.Close.Value) : _dvol;
                break;
            case Markets.CrowdVenue:
                _crowd[reading.Symbol.Value[..^4]] = (slot, (double)bar.Close.Value);
                break;
            default:
                MarketKey market = Markets.ClosedMarket(reading);
                if (!_closes.TryGetValue(market, out SortedList<long, double>? closes))
                {
                    _closes[market] = closes = [];
                }

                closes[slot] = (double)bar.Close.Value;
                if (closes.Count > BetaBars + 1)
                {
                    closes.RemoveAt(0);
                }

                if (!_traded.TryGetValue(market, out (long Slot, decimal) last) || last.Slot <= slot)
                {
                    _traded[market] = (slot, bar.Volume.Value * bar.Close.Value);
                }

                break;
        }
    }

    protected override void OnOrderRejected(OrderRejected e) => Log.LogWarning("{Market} refused an order: {Reason}", e.MarketKey, e.Reason);

    // ----- The clock -----

    // One minute past each 8-hour close every price, funding payment and reading of that moment has arrived. The coin leg
    // follows a minute later, once it is known which shorts were really filled.
    private void ScheduleNext()
    {
        UnixNanos close = Clock.Timestamp.FloorTo(Slot).AddNanos(Slot);
        SetTimeAlert("review", close.AddNanos(UnixNanos.NanosPerMinute), _ =>
        {
            Review(close.Value / Slot);
            SetTimeAlert("hedge", close.AddNanos(2 * UnixNanos.NanosPerMinute), _ => MatchCoinsToShorts());
            ScheduleNext();
        });
    }

    // Live the same happens, but the clock is looked at every few seconds instead of set once: a computer that sleeps, a feed
    // that is late and a program that was off at midnight all end in a decision taken as soon as it can be.
    private void LookAtTheClock()
    {
        UnixNanos now = Clock.Timestamp;
        long close = (now.Value - UnixNanos.NanosPerMinute) / Slot;
        bool behind = Behind(now), again = _reviewed != long.MinValue && _tries < 10 && now.Value - _lastTry.Value >= UnixNanos.NanosPerMinute;
        if (behind && (again || close != _reviewed))
        {
            Log.LogWarning("Prices come late. Nothing is sent until they are current, or for ten minutes at most");
            return;
        }

        if (again)
        {
            // The coins follow the shorts, and what the market was too thin for is tried again every minute for a while. This
            // comes first: shorts without their coins must not wait for a review.
            if (_tries++ > 0)
            {
                Trade();
            }

            _lastTry = now;
            MatchCoinsToShorts();
        }

        if (close == _reviewed || HasPendingRequests || _toWatch.Count > 0)
        {
            return;
        }

        _waited++;
        bool ready = Ready(close);
        MarketKey[] past = _reviewed != long.MinValue || _asked >= 5 ? [] : [.. PastMissing(), .. FundingMissing()];
        if (!ready || past.Length > 0)
        {
            if (_waited % 8 == 0)
            {
                Log.LogWarning("Waiting for {What}", past.Length > 0 ? $"the past of {past.Length} markets, {past[0]} among them" : $"the closed prices of {new UnixNanos(close * Slot)}");
                if (_reviewed == long.MinValue)
                {
                    _asked += ready ? 1 : 0;
                    AskForThePast();
                }
            }

            return;
        }

        // Every price is worth two minutes of waiting; those of what is held already, any wait.
        MarketKey[] unseen = [.. Cache.PositionsOpen().Select(p => p.MarketKey).Where(k => !_quotes.ContainsKey(k)).Distinct()];
        if (unseen.Length > 0 || !Quoted(HubBitcoin) || (_waited < 8 && !Cache.Instruments().Select(i => i.Id).Where(k => !Markets.IsReading(k)).All(Quoted)))
        {
            if (_waited % 8 == 0)
            {
                Log.LogWarning("Nothing is decided without a price of {Markets}", unseen.Length > 0 ? string.Join(' ', unseen.Select(k => k.ToString())) : HubBitcoin.ToString());
            }

            return;
        }

        if (_reviewed == long.MinValue)
        {
            Log.LogInformation("History is in: {Closes} closed prices of Bitcoin, {Coins} crowd readings, DVOL {Dvol}", _closes[HubBitcoin].Count, _crowd.Count,
                OptionsForecast(close) is { } dvol ? dvol.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) : "missing");
        }

        Review(close);
        _reviewed = close;
        _lastTry = now;
        _tries = _waited = 0;
    }

    // Sixty days of prices come first, because betas need them; Bitcoin's close is the last thing to arrive of any moment.
    private bool Ready(long now) => _closes.TryGetValue(HubBitcoin, out SortedList<long, double>? closes) && closes.Count > BetaBars && closes.ContainsKey(now);

    private void Review(long now)
    {
        // Money on its way between two exchanges has left one and not reached the other, or the other way round.
        decimal equity = Config.Venues.Sum(v => Equity(new Venue(v))) + Treasury.Pending.Where(t => t.Due <= Clock.Timestamp.Value).Sum(t => t.Amount);
        _lastReview = Clock.Timestamp;
        bool known = EquityIsKnown();
        _peak = known ? Math.Max(_peak, equity) : _peak;
        if (known && !_stopped && equity < _peak * (1m - Config.StopDrawdown))
        {
            _stopped = true;
            Log.LogWarning("Equity {Equity} is {Limit:P0} below its peak {Peak}: closing everything for good", equity, Config.StopDrawdown, _peak);
        }

        bool daily = now - (now % 3) > _decided;
        if (_stopped)
        {
            Forget();
        }
        else if (!Ready(now))
        {
            return;
        }
        else
        {
            if (daily)
            {
                Route(now, equity);
                RankCrowd(now);
                _decided = now - (now % 3);
            }

            LeaveCollapsedCoins(now);
            LeaveStretchedVenues();
        }

        SetTargets(now, equity, daily);
        Trade();
        _routed.Clear();
        foreach (string coin in _pairs.Keys)
        {
            foreach (MarketKey market in Config.Venues.Select(v => Markets.Perpetual(v, coin)))
            {
                _routed[market] = Planned(coin, market);
            }
        }

        if (daily && !_stopped)
        {
            MoveMargin(equity, now);
        }

        Log.LogInformation("{Close} {Kind}: equity {Equity:F0}, shorts {Routes}, crowd book {Longs} long and {Shorts} short at {Scale:P0} size", new UnixNanos(now * Slot), daily ? "decision" : "check", equity,
            string.Join(' ', _pairs.Where(p => p.Value.Home is not null).Select(p => $"{p.Key}@{p.Value.At ?? "(waiting for " + p.Value.Home + ")"}")), _weights.Values.Count(w => w > 0), _weights.Values.Count(w => w < 0), RiskScale(now));
    }

    // Live, coins at today's price against shorts at yesterday's show a gain or a loss nobody made, and just after a restart a
    // transfer may be told of twice. The highest equity and the stop are for good, so they wait for a better moment.
    private bool EquityIsKnown() => !Live
        || (Cache.PositionsOpen().All(p => Quoted(p.MarketKey) || (Clock.Timestamp.Value / Slot) - (_quotes[p.MarketKey].EventTime.Value / Slot) > 1)
            && (_reviewed != long.MinValue || !Treasury.Pending.Any(t => t.Due <= Clock.Timestamp.Value)));

    private void Forget()
    {
        _weights.Clear();
        foreach (Pair pair in _pairs.Values)
        {
            pair.Clear();
        }
    }

    // ----- Funding router -----

    private void Route(long now, decimal equity)
    {
        int cap = Math.Max(1, (int)(Config.VenueCap * _pairs.Count));
        decimal leg = Leg(equity);
        foreach ((string coin, Pair pair) in _pairs)
        {
            MarketKey spot = Markets.Spot(coin);
            if (pair.Home is not null && (Late(spot, now) || Late(Markets.Perpetual(pair.Home, coin), now) || (pair.At is not null && Late(Markets.Perpetual(pair.At, coin), now))
                || (Live && WeeklyFunding(Markets.Perpetual(pair.Home, coin), now) is null)))
            {
                continue;
            }

            Dictionary<string, double> pays = Config.Venues
                .Where(v => Fresh(Markets.Perpetual(v, coin), now) && Fresh(spot, now))
                .Select(v => (Venue: v, Pays: WeeklyFunding(Markets.Perpetual(v, coin), now)))
                .Where(p => p.Pays is not null)
                .ToDictionary(p => p.Venue, p => p.Pays!.Value);

            // A pair opens only where 1% of what traded in the last eight hours covers it, on both legs.
            string? best = pays.Keys
                .Where(v => v == pair.Home || _pairs.Values.Count(p => p.Home == v) < cap)
                .Where(v => v == pair.Home || Math.Min(_traded[Markets.Perpetual(v, coin)].Dollars, _traded[spot].Dollars) >= 100m * leg)
                .OrderByDescending(v => pays[v]).ThenBy(v => v, StringComparer.Ordinal).FirstOrDefault();
            if (pair.Home is null)
            {
                pair.Home = best is not null && pays[best] > Config.EnterFunding ? best : null;
            }
            else if (best is null || pays[best] < Config.LeaveFunding)
            {
                pair.Home = null;
            }
            else if (!pays.TryGetValue(pair.Home, out double current) || pays[best] > current + Config.SwitchGain)
            {
                pair.Home = best;
            }

            // The short moves only once its new exchange holds the margin for it; MoveMargin sends that the day before.
            if (pair.Home is null)
            {
                pair.Clear();
            }
            else if (pair.Home != pair.At && (pair.Home == Markets.Hub || Margin(new Venue(pair.Home)) >= MarginNeeded(pair.Home, leg, coin) * 0.9m))
            {
                pair.At = pair.Home;
                pair.Size = 0m;
            }

            decimal price = Price(spot);
            if (pair.At is not null && Math.Abs((pair.Size * price) - leg) > leg / 4m)
            {
                pair.Size = leg / price;
            }
        }
    }

    // What the pair's coins cost, so that coins plus two thirds of that in margin use up the router's share.
    private decimal Leg(decimal equity) => equity * Config.RouterShare / (1m + MarginPerShort) / Math.Max(1, _pairs.Count);

    private decimal MarginNeeded(string venue, decimal leg, string? joining = null) =>
        venue == Markets.Hub ? 0m : MarginPerShort * _pairs.Where(p => p.Key == joining || p.Value.At == venue).Sum(p => p.Key == joining ? leg : p.Value.Size * Price(Markets.Spot(p.Key)));

    private double? WeeklyFunding(MarketKey market, long now)
    {
        if (!_funding.TryGetValue(market, out SortedList<long, decimal>? paid))
        {
            return null;
        }

        // Payments are stamped a moment after the hour they settle.
        long end = (now * Slot) + UnixNanos.NanosPerMinute, start = end - (7 * UnixNanos.NanosPerDay);
        KeyValuePair<long, decimal>[] week = [.. paid.Where(p => p.Key > start && p.Key <= end)];

        // Fewer than six days of payments is a market that has only just opened.
        return week.Length == 0 || week[0].Key > end - (6 * UnixNanos.NanosPerDay) ? null : (double)week.Sum(p => p.Value) * 365 / 7;
    }

    // ----- Crowd book -----

    private void RankCrowd(long now)
    {
        string[] coins = [.. _crowd.Where(c => now - c.Value.Slot < 3).Select(c => c.Key)
            .Where(c => Fresh(Markets.Perpetual(Markets.Hub, c), now) && !(_barred.TryGetValue(c, out long until) && now < until) && Volatility(c, now) > 0)
            .Order(StringComparer.Ordinal)];
        double[] aim = new double[coins.Length];
        if (coins.Length >= 8)
        {
            string[] source = Config.CrowdShuffle > 0 ? Shuffled(coins, now) : coins;
            double[] beta = [.. coins.Select(c => Beta(c, now))];
            int[] order = [.. Enumerable.Range(0, coins.Length).OrderBy(i => _crowd[source[i]].Ratio).ThenBy(i => source[i], StringComparer.Ordinal)];
            for (int rank = 0; rank < order.Length; rank++)
            {
                aim[order[rank]] = (((order.Length - 1) / 2.0) - rank) / Volatility(coins[order[rank]], now);
            }

            Shape(aim, beta, Config.MaxCoinShare);
        }

        Dictionary<string, double> target = coins.Zip(aim).ToDictionary(p => p.First, p => p.Second);
        foreach (string coin in _weights.Keys.Union(coins).Where(c => !Late(Markets.Perpetual(Markets.Hub, c), now)).ToArray())
        {
            double weight = (Smoothing * _weights.GetValueOrDefault(coin)) + ((1 - Smoothing) * target.GetValueOrDefault(coin));
            if (Math.Abs(weight) < 0.001 && !target.ContainsKey(coin))
            {
                _weights.Remove(coin);
            }
            else
            {
                _weights[coin] = weight;
            }
        }
    }

    /// <summary>Makes a book that adds up to one and has no opinion on the whole market: no net dollars and no net sensitivity to
    /// Bitcoin. Holding every coin under its limit is done over and over beside that, because each undoes a little of the other.</summary>
    public static void Shape(double[] weights, double[] beta, double most)
    {
        double meanBeta = beta.Average(), spread = beta.Sum(b => (b - meanBeta) * (b - meanBeta));
        for (int pass = 0; pass < 20; pass++)
        {
            double meanWeight = weights.Average();
            double slope = spread < 1e-12 ? 0 : weights.Zip(beta).Sum(p => p.First * (p.Second - meanBeta)) / spread;
            for (int i = 0; i < weights.Length; i++)
            {
                weights[i] -= meanWeight + (slope * (beta[i] - meanBeta));
            }

            double gross = weights.Sum(Math.Abs);
            for (int i = 0; i < weights.Length; i++)
            {
                weights[i] = pass == 19 ? weights[i] / gross : Math.Clamp(weights[i] / gross, -most, most);
            }
        }
    }

    private string[] Shuffled(string[] coins, long now)
    {
        string[] mixed = [.. coins];
        DateTimeOffset date = new UnixNanos(now * Slot).ToDateTimeOffset();
        new Random((Config.CrowdShuffle * 10_000) + (date.Year * 12) + date.Month).Shuffle(mixed);
        return mixed;
    }

    private void LeaveCollapsedCoins(long now)
    {
        foreach ((string coin, double weight) in _weights.ToArray())
        {
            if (Config.CollapseMove > 0 && _closes.TryGetValue(Markets.Perpetual(Markets.Hub, coin), out SortedList<long, double>? closes)
                && closes.TryGetValue(now, out double last) && closes.TryGetValue(now - 3, out double before)
                && Math.Sign(weight) * ((last / before) - 1) < -Config.CollapseMove)
            {
                _weights.Remove(coin);
                _barred[coin] = now + 90;
                Log.LogWarning("{Coin} moved {Move:P0} against the book in a day: closed and barred for 30 days", coin, (last / before) - 1);
            }
        }
    }

    /// <summary>How much of its share the crowd book may use, from what options traders and the coins themselves say is coming.</summary>
    private double RiskScale(long now)
    {
        if (Config.CalmVolatility <= 0)
        {
            return 1;
        }

        List<double> moves = [];
        for (long slot = now - VolatilityBars + 1; slot <= now; slot++)
        {
            double[] each = [.. _weights.Keys.Select(c => Move(Markets.Perpetual(Markets.Hub, c), slot)).Where(m => !double.IsNaN(m))];
            if (each.Length > 0)
            {
                moves.Add(each.Average());
            }
        }

        // With one of the two missing the other has to do. With neither, nothing is known and the book is kept small.
        double? realised = moves.Count == 0 ? null : 100 * Math.Sqrt(moves.Average(m => m * m) * BarsPerYear);
        double? forecast = (realised + OptionsForecast(now)) / 2 ?? realised ?? OptionsForecast(now);
        return forecast is { } f ? Math.Clamp(Config.CalmVolatility / f, 0.3, 1) : 0.3;
    }

    // Deribit can be shut or late. A reading three days old says nothing about tomorrow.
    private double? OptionsForecast(long now) => _dvol.Slot >= now - 9 ? _dvol.Value : null;

    // ----- Risk, targets and orders -----

    // A short that has eaten its margin faster than a transfer can refill it is closed with its coins, before the exchange does it.
    private void LeaveStretchedVenues()
    {
        foreach (string venue in Config.Venues.Where(v => v != Markets.Hub))
        {
            decimal shorts = _pairs.Where(p => p.Value.At == venue).Sum(p => p.Value.Size * Price(Markets.Spot(p.Key)));
            if (shorts > 0m && shorts > 3m * Equity(new Venue(venue)))
            {
                Log.LogWarning("Shorts on {Venue} are more than three times its equity: closing them", venue);
                foreach (Pair pair in _pairs.Values.Where(p => p.At == venue))
                {
                    pair.Clear();
                }
            }
        }
    }

    private void SetTargets(long now, decimal equity, bool daily)
    {
        _targets.Clear();
        foreach (Position held in Cache.PositionsOpen().Where(p => Markets.IsPerpetual(p.MarketKey)))
        {
            _targets[held.MarketKey] = 0m;
        }

        foreach ((string coin, Pair pair) in _pairs)
        {
            foreach (MarketKey market in Config.Venues.Select(v => Markets.Perpetual(v, coin)))
            {
                _targets[market] = Planned(coin, market);
            }
        }

        // On the hub one contract can carry both books, so the crowd's part is what is left after the router's short.
        decimal book = equity * Config.CrowdShare, scale = (decimal)RiskScale(now);
        foreach ((string coin, double weight) in _weights)
        {
            MarketKey market = Markets.Perpetual(Markets.Hub, coin);
            decimal held = Portfolio.NetPosition(market) - _routed.GetValueOrDefault(market);
            if (!Fresh(market, now))
            {
                // Late is kept as it is; gone is closed.
                _targets[market] = _targets.GetValueOrDefault(market) + (Late(market, now) ? held : 0m);
                continue;
            }

            if (daily)
            {
                // A change worth less than a quarter of a percent of the book is not worth its fees.
                decimal wanted = (decimal)weight * book * scale / Price(market);
                _crowdSizes[coin] = Math.Abs(wanted - held) * Price(market) < book * 0.0025m ? held : wanted;
            }

            // Between the daily decisions the size stays what it was meant to be, also where the market was too thin for it.
            _targets[market] = _targets.GetValueOrDefault(market) + _crowdSizes.GetValueOrDefault(coin, held);
        }
    }

    private decimal Planned(string coin, MarketKey market) => _pairs[coin] is { At: not null } pair && pair.At == market.Venue.Value ? -pair.Size : 0m;

    private void Trade()
    {
        foreach (MarketKey market in _targets.Keys.OrderBy(k => k.Value, StringComparer.Ordinal))
        {
            Send(market, _targets[market] - Portfolio.NetPosition(market));
        }
    }

    // The coins only ever match shorts that exist. A short that was refused, liquidated or cut leaves nothing unhedged behind it.
    private void MatchCoinsToShorts()
    {
        foreach (string coin in _pairs.Keys)
        {
            decimal shorts = 0m;
            foreach (MarketKey market in Config.Venues.Select(v => Markets.Perpetual(v, coin)))
            {
                if (_targets.TryGetValue(market, out decimal target))
                {
                    // The router's short here is its plan plus whatever the last order left unfilled.
                    shorts -= _routed.GetValueOrDefault(market) + (Portfolio.NetPosition(market) - target);
                }
            }

            MarketKey spot = Markets.Spot(coin);
            Send(spot, Math.Max(0m, shorts) - Portfolio.NetPosition(spot));
        }
    }

    private void Send(MarketKey market, decimal change)
    {
        // A market with no new price for a day has closed. Its position left at the last price; nothing more can trade there.
        if (Cache.Instrument(market) is not { } instrument || !_quotes.TryGetValue(market, out QuoteTick quote)
            || (Clock.Timestamp.Value / Slot) - (quote.EventTime.Value / Slot) > 1)
        {
            return;
        }

        Quantity quantity = instrument.MakeQuantity(Math.Abs(change));
        if (quantity.Value * Price(market) < SmallestOrder || (instrument.MinQuantity is { } least && quantity.Value < least.Value))
        {
            return;
        }

        if (Live && !Quoted(market))
        {
            Log.LogWarning("{Market} has given no price for ten minutes, so nothing is traded there", market);
            return;
        }

        SubmitOrder(OrderFactory.Market(market, change > 0m ? OrderSide.Buy : OrderSide.Sell, quantity, TimeInForce.Ioc));
    }

    // Once a day cash follows the shorts: each exchange is brought back to two thirds of what is shorted there plus a reserve.
    private void MoveMargin(decimal equity, long now)
    {
        decimal leg = Leg(equity);
        decimal spare = Equity(Hub) - _pairs.Sum(p => p.Value.Size * Price(Markets.Spot(p.Key))) - (equity * Config.CrowdShare)
            - (MarginPerShort * _pairs.Where(p => p.Value.At == Markets.Hub).Sum(p => p.Value.Size * Price(Markets.Spot(p.Key))));
        foreach (Venue venue in Config.Venues.Where(v => v != Markets.Hub).Select(v => new Venue(v)))
        {
            if (Treasury.Pending.Any(t => t.Venue == venue.Value))
            {
                continue;
            }

            decimal held = Margin(venue);
            decimal needed = (equity * ReserveShare) + MarginNeeded(venue.Value, leg)
                + (MarginPerShort * leg * _pairs.Values.Count(p => p.Home == venue.Value && p.At != venue.Value));
            if (held < needed * 0.85m && spare > 0m)
            {
                decimal send = Math.Min(needed - held, spare);
                spare -= send;
                Move(Hub, venue, send, now);
            }
            else if (held > needed * 1.5m)
            {
                Move(venue, Hub, held - needed, now);
            }
        }
    }

    private void Move(Venue from, Venue to, decimal amount, long now)
    {
        amount = decimal.Round(amount, 2);
        Log.LogInformation("Transfer {Amount} dollars from {From} to {To}", amount, from, to);
        Treasury.Move((from, DollarOf(from)), (to, DollarOf(to)), amount, new UnixNanos((now + 1) * Slot));
    }

    // ----- Reading the market -----

    // A closed bar of this moment, and a live price young enough to trade on.
    private bool Fresh(MarketKey market, long now) => _closes.TryGetValue(market, out SortedList<long, double>? closes) && closes.ContainsKey(now) && Quoted(market);

    // Live, a market whose closed price is missing is late, not dead, as long as it still trades or had one eight hours ago.
    private bool Late(MarketKey market, long now) => Live && !Fresh(market, now)
        && (Quoted(market) || (_closes.TryGetValue(market, out SortedList<long, double>? closes) && (closes.ContainsKey(now) || closes.ContainsKey(now - 1))));

    // Binance holds the coins and most of the money, and its Bitcoin price comes several times a second. When that is seconds old,
    // the line or this computer cannot keep up. It is worth a wait, but not for ever: a clock that is wrong looks the same.
    private bool Behind(UnixNanos now)
    {
        if (_quotes.TryGetValue(HubBitcoin, out QuoteTick quote) && now.Value - quote.EventTime.Value < 3 * UnixNanos.NanosPerSecond)
        {
            _behindSince = null;
            return false;
        }

        _behindSince ??= now;
        return now.Value - _behindSince.Value.Value < 10 * UnixNanos.NanosPerMinute;
    }

    private bool Quoted(MarketKey market) => _quotes.TryGetValue(market, out QuoteTick quote) && Clock.Timestamp.Value - quote.EventTime.Value < 10 * UnixNanos.NanosPerMinute;

    private decimal Price(MarketKey market) => _quotes.TryGetValue(market, out QuoteTick quote) ? (quote.Bid.Value + quote.Ask.Value) / 2m : 0m;

    // Hyperliquid settles in USDC and the others in USDT. Both count as a dollar.
    private decimal Cash(Venue venue) => Dollars.Sum(d => Portfolio.Account(venue)?.BalanceTotal(d)?.Amount ?? 0m);

    private Currency DollarOf(Venue venue) => Dollars.FirstOrDefault(d => (Portfolio.Account(venue)?.BalanceTotal(d)?.Amount ?? 0m) != 0m) ?? Currencies.USDT;

    private decimal Equity(Venue venue)
    {
        IReadOnlyDictionary<Currency, Money> open = Portfolio.UnrealizedPnls(venue);
        return Cash(venue) + Dollars.Sum(d => open.TryGetValue(d, out Money money) ? money.Amount : 0m);
    }

    // Cash an exchange accepts as margin: the engine does not count what an open position has gained, only what it has lost.
    private decimal Margin(Venue venue) => Math.Min(Cash(venue), Equity(venue));

    private double Move(MarketKey market, long slot) =>
        _closes.TryGetValue(market, out SortedList<long, double>? closes) && closes.TryGetValue(slot, out double last) && closes.TryGetValue(slot - 1, out double before)
            ? (last / before) - 1 : double.NaN;

    private double Volatility(string coin, long now)
    {
        double[] moves = [.. Enumerable.Range(0, VolatilityBars).Select(i => Move(Markets.Perpetual(Markets.Hub, coin), now - i)).Where(m => !double.IsNaN(m))];
        return moves.Length < 15 ? 0 : Math.Sqrt(moves.Average(m => m * m) * BarsPerYear);
    }

    private double Beta(string coin, long now)
    {
        (double Coin, double Bitcoin)[] moves = [.. Enumerable.Range(0, BetaBars).Select(i => (Move(Markets.Perpetual(Markets.Hub, coin), now - i), Move(HubBitcoin, now - i))).Where(m => !double.IsNaN(m.Item1) && !double.IsNaN(m.Item2))];
        if (moves.Length < 60)
        {
            return 1;
        }

        double coinMean = moves.Average(m => m.Coin), bitcoinMean = moves.Average(m => m.Bitcoin);
        return moves.Sum(m => (m.Coin - coinMean) * (m.Bitcoin - bitcoinMean)) / moves.Sum(m => (m.Bitcoin - bitcoinMean) * (m.Bitcoin - bitcoinMean));
    }

    private sealed record Memory(decimal Peak, bool Stopped, Dictionary<string, double> Weights, Dictionary<string, long> Barred,
        Dictionary<string, Pair> Pairs, Dictionary<string, decimal> Routed, Dictionary<string, decimal> CrowdSizes, IReadOnlyList<Transfer> Transfers, long Decided = long.MinValue);

    /// <summary>One coin of the router: the exchange chosen for its short, the exchange the short is on, and how many coins.</summary>
    private sealed class Pair
    {
        public string? Home { get; set; }

        public string? At { get; set; }

        public decimal Size { get; set; }

        public void Clear()
        {
            Home = At = null;
            Size = 0m;
        }
    }
}
