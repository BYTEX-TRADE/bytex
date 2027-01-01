using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Astrorehan.ThinBook;

/// <summary>
/// Watches the two perpetuals an exchange lists on the same coin, one margined in the coin and one in dollars. When forced orders
/// push the thin coin-margined one away from the other, it sells the dear contract, buys the cheap one and waits until they meet.
/// </summary>
public sealed class ThinBookStrategy : Strategy<ThinBookConfig>
{
    private readonly List<Pair> _pairs = [];
    private readonly Dictionary<MarketKey, Leg> _legs = [];
    private readonly HashSet<(string Venue, long Day)> _skip = [];
    private long _scheduled;

    public ThinBookStrategy(ThinBookConfig config)
        : base(config)
    {
        foreach (string[] entry in config.SkipDays.Select(x => x.Split(' ')))
        {
            DateOnly day = DateOnly.ParseExact(entry[1], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            _skip.Add((entry[0], day.DayNumber - new DateOnly(1970, 1, 1).DayNumber));
        }
    }

    protected override void OnStart()
    {
        SamplingRule minutes = CandleSeries.Parse("bx-candle:v2/X/X/minute/1/last/provider").Spec;
        foreach ((string venue, string suffix) in Config.Venues.Zip(Config.CoinMarginedSuffixes))
        {
            Dictionary<string, Instrument> listed = Cache.Instruments(new Venue(venue)).ToDictionary(x => x.Id.Symbol.Value);
            foreach (string symbol in listed.Keys.Where(x => x.EndsWith(suffix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
            {
                if (listed.TryGetValue(symbol[..^suffix.Length] + Config.DollarMarginedSuffix, out Instrument? dollar))
                {
                    _pairs.Add(new Pair(venue, new Leg(listed[symbol]), new Leg(dollar), new GapHistory(Config.MedianMinutes, Config.MedianNeeded)));
                }
            }
        }

        foreach (Leg leg in _pairs.SelectMany(x => new[] { x.Coin, x.Dollar }))
        {
            _legs[leg.Instrument.Id] = leg;
            SubscribeBars(new CandleSeries(leg.Instrument.Id, minutes));
        }
    }

    protected override void OnBar(Bar bar)
    {
        Leg leg = _legs[bar.CandleSeries.MarketKey];
        leg.Minute = bar.CreatedTime.Value / UnixNanos.NanosPerMinute;
        leg.Close = bar.Close.Value;
        leg.Turnover = bar.Close.Value * bar.Volume.Value;
        if (_scheduled != leg.Minute)
        {
            // One nanosecond later the other candles of this minute have arrived too.
            _scheduled = leg.Minute;
            long minute = leg.Minute;
            SetTimeAlert($"minute-{minute}", new UnixNanos((minute * UnixNanos.NanosPerMinute) + 1), e => Decide(minute));
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        Leg leg = _legs[e.MarketKey];
        leg.Held += e.OrderSide == OrderSide.Buy ? e.LastQty.Value : -e.LastQty.Value;
    }

    protected override void OnOrderRejected(OrderRejected e) => Log.LogError("Order rejected: {Event}", e);

    protected override void OnOrderDenied(OrderDenied e) => Log.LogError("Order denied: {Event}", e);

    private void Decide(long minute)
    {
        List<(Pair Pair, double Distance)> signals = [];
        foreach (Pair pair in _pairs)
        {
            if (pair.Coin.Minute != minute || pair.Dollar.Minute != minute)
            {
                continue;
            }

            double gap = Math.Log((double)pair.Coin.Close) - Math.Log((double)pair.Dollar.Close);
            double? distance = gap - pair.Gaps.Median(minute);
            pair.Gaps.Add(minute, gap);
            if (pair.Side != 0)
            {
                Manage(pair, distance, minute);
            }
            else if (distance is { } z && Math.Abs(z) > Config.Entry && pair.Coin.Turnover >= Config.MinimumTurnover
                     && !_skip.Contains((pair.Venue, (minute - 1) / (24 * 60))))
            {
                signals.Add((pair, z));
            }
        }

        int free = Config.MaximumTrades - _pairs.Count(x => x.Side != 0);
        foreach ((Pair pair, double z) in signals.OrderByDescending(x => Math.Abs(x.Distance)).Take(Math.Max(free, 0)))
        {
            pair.Side = z > 0d ? -1 : 1;
            pair.Opened = minute;
            pair.Coin.Goal = pair.Side * Units(pair.Coin);
            pair.Dollar.Goal = -pair.Side * Units(pair.Dollar);
            Work(pair);
        }
    }

    /// <summary>Closes the trade when the gap is back at its normal value or time is up, and completes what was only filled in part.</summary>
    private void Manage(Pair pair, double? distance, long minute)
    {
        if (distance * pair.Side >= 0d || minute - pair.Opened > Config.MaximumMinutes)
        {
            pair.Coin.Goal = 0m;
            pair.Dollar.Goal = 0m;
            if (pair.Coin.Held == 0m && pair.Dollar.Held == 0m)
            {
                pair.Side = 0;
            }
        }

        Work(pair);
    }

    private decimal Units(Leg leg) => leg.Instrument.MakeQuantity(Config.Leg / leg.Close).Value;

    /// <summary>Market orders for the opening price of the next minute. What does not fill there expires and is sent again a minute later.</summary>
    private void Work(Pair pair)
    {
        foreach (Leg leg in new[] { pair.Coin, pair.Dollar })
        {
            MarketKey key = leg.Instrument.Id;
            decimal change = leg.Goal - leg.Held;
            if (change != 0m && Cache.OrdersOpen(key.Venue, key).Count == 0)
            {
                OrderSide side = change > 0m ? OrderSide.Buy : OrderSide.Sell;
                SubmitOrder(OrderFactory.MarketToLimit(key, side, leg.Instrument.MakeQuantity(Math.Abs(change)), TimeInForce.AtTheOpen));
            }
        }
    }

    private sealed class Leg(Instrument instrument)
    {
        public Instrument Instrument { get; } = instrument;

        /// <summary>The minute in which the last candle ended.</summary>
        public long Minute { get; set; }

        public decimal Close { get; set; }

        public decimal Turnover { get; set; }

        public decimal Goal { get; set; }

        public decimal Held { get; set; }
    }

    private sealed class Pair(string venue, Leg coin, Leg dollar, GapHistory gaps)
    {
        public string Venue { get; } = venue;

        public Leg Coin { get; } = coin;

        public Leg Dollar { get; } = dollar;

        public GapHistory Gaps { get; } = gaps;

        /// <summary>1 when the coin-margined contract was bought, -1 when it was sold, 0 without a trade.</summary>
        public int Side { get; set; }

        public long Opened { get; set; }
    }
}
