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

namespace Sireadell.ClosedOnSunday;

/// <summary>
/// Buys the same amount in each market once a week: on Sunday evening if the price is below Friday's close, otherwise on
/// Monday morning. It never sells.
/// </summary>
/// <remarks>
/// It works one second after each full hour, when the candles that ended with that hour are in. An order fills at the open
/// of the next candle. What a thin candle does not fill is sent again an hour later, until the next Friday.
/// </remarks>
public sealed class ClosedOnSundayStrategy : Strategy<ClosedOnSundayConfig>
{
    private const long Hour = 3_600_000_000_000L;
    private const long Second = 1_000_000_000L;

    /// <summary>No order goes to a market whose last trade is older than this many hours.</summary>
    private const long Fresh = 3;

    private readonly Market[] _markets;

    public ClosedOnSundayStrategy(ClosedOnSundayConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Require(config.Markets is { Count: > 0 } && config.Markets.Distinct(StringComparer.Ordinal).Count() == config.Markets.Count, nameof(config.Markets), "one or more different markets");
        Require(config.Amounts is not null && config.Amounts.Count == config.Markets.Count && config.Amounts.All(a => a > 0m), nameof(config.Amounts), "one amount above 0 for each market");
        Require(config.ShiftDays is >= 0 and <= 6, nameof(config.ShiftDays), "from 0 to 6");
        Require(config.DelayHours is >= 0 and <= 11, nameof(config.DelayHours), "from 0 to 11");
        Require(config.MinShare is > 0m and < 1m, nameof(config.MinShare), "between 0 and 1");
        Venue venue = new(config.Venue);
        _markets = [.. config.Markets.Select((symbol, i) => new Market(new MarketKey(new Symbol(symbol), venue), config.Amounts![i]))];
    }

    protected override void OnStart()
    {
        foreach (Market market in _markets)
        {
            if (Cache.Instrument(market.Key) is null)
            {
                Log.LogError("{Market} is not in the run. No data will be subscribed.", market.Key);
                return;
            }
        }

        foreach (Market market in _markets)
        {
            SubscribeBars(new CandleSeries(market.Key, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last)));
        }

        long next = ((Clock.Timestamp.Value / Hour) + 1L) * Hour;
        SetTimer("hour", TimeSpan.FromHours(1), new UnixNanos(next + Second), callback: e => EachHour(e.EventTime.Value / Hour));
    }

    protected override void OnBar(Bar bar)
    {
        // A candle in which nothing traded repeats an old price, so it is not counted as one.
        if (!bar.Volume.IsZero && Array.Find(_markets, m => m.Key == bar.CandleSeries.MarketKey) is { } market)
        {
            (market.Close, market.At) = (bar.Close.Value, bar.EventTime.Value / Hour);
        }
    }

    private void EachHour(long hour)
    {
        Moment moment = WeekendRule.At(hour, Config.ShiftDays, Config.DelayHours);
        foreach (Market market in _markets)
        {
            decimal? price = market.At == hour ? market.Close : null;
            switch (moment)
            {
                case Moment.FridayPrice:
                    if (Unspent(market))
                    {
                        Log.LogWarning("{Market}: {Left} of last week's amount could not be spent and is given up", market.Key, market.Left);
                    }

                    if (market.Order is { IsClosed: false } old)
                    {
                        CancelOrder(old);
                    }

                    // A market's first week begins on the first Friday after its first trade.
                    (market.Friday, market.Sunday, market.Left, market.Due) = (price, null, 0m, market.At >= 0);
                    break;

                case Moment.SundayPrice:
                    market.Sunday = price;
                    break;

                // Each week begins on Friday. A strategy that starts on a Saturday waits for the next one.
                case Moment.First when market.Due && WeekendRule.BuysFirst(Config.Pick, market.Friday, market.Sunday):
                case Moment.Second when market.Due:
                    (market.Left, market.Due) = (market.Amount, false);
                    Log.LogInformation("{Market}: buy for {Amount}, Friday {Friday}, Sunday {Sunday}", market.Key, market.Amount, market.Friday, market.Sunday);
                    break;

                default:
                    break;
            }

            if (Unspent(market) && market.Order is not { IsClosed: false } && hour - market.At < Fresh)
            {
                // The order names the money and not the coins, so a jump at the open cannot make it spend more.
                market.Order = OrderFactory.MarketToLimit(market.Key, OrderSide.Buy, new Quantity(decimal.Round(market.Left, 2, MidpointRounding.ToZero), 2), TimeInForce.AtTheOpen, quoteQuantity: true);
                SubmitOrder(market.Order);
            }
        }
    }

    private bool Unspent(Market market) => market.Left >= Config.MinShare * market.Amount;

    protected override void OnOrderFilled(OrderFilled e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (Array.Find(_markets, m => m.Key == e.MarketKey) is { } market)
        {
            market.Left -= e.LastQty.Value * e.LastPx.Value;
        }
    }

    protected override void OnStop()
    {
        foreach (Market market in _markets.Where(m => m.Order is { IsClosed: false }))
        {
            CancelOrder(market.Order!);
        }
    }

    protected override IDictionary<string, byte[]> OnSave() => _markets.ToDictionary(
        m => m.Key.Symbol.Value,
        m => Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{m.Friday};{m.Sunday};{m.Left};{(m.Due ? 1 : 0)};{m.Close};{m.At}")),
        StringComparer.Ordinal);

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        foreach (Market market in _markets)
        {
            if (state.TryGetValue(market.Key.Symbol.Value, out byte[]? saved))
            {
                string[] f = Encoding.UTF8.GetString(saved).Split(';');
                (market.Friday, market.Sunday, market.Left) = (Number(f[0]), Number(f[1]), Number(f[2]) ?? 0m);
                (market.Due, market.Close, market.At) = (f[3] == "1", Number(f[4]) ?? 0m, long.Parse(f[5], CultureInfo.InvariantCulture));
            }
        }
    }

    private static decimal? Number(string text) => text.Length == 0 ? null : decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static void Require(bool holds, string name, string range)
    {
        if (!holds)
        {
            throw new ArgumentOutOfRangeException(name, $"{name} must be {range}.");
        }
    }

    private sealed class Market(MarketKey key, decimal amount)
    {
        public MarketKey Key { get; } = key;

        public decimal Amount { get; } = amount;

        /// <summary>The two prices that decide. Null when the market did not trade in the hour before.</summary>
        public decimal? Friday { get; set; }

        public decimal? Sunday { get; set; }

        /// <summary>True from Friday until this week's purchase is decided, so there is one a week and no second.</summary>
        public bool Due { get; set; }

        /// <summary>What is still to be spent this week.</summary>
        public decimal Left { get; set; }

        public Order? Order { get; set; }

        /// <summary>The last price at which something traded, and the hour at the end of that candle.</summary>
        public decimal Close { get; set; }

        public long At { get; set; } = -1;
    }
}
