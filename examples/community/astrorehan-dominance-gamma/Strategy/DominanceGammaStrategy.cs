using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Astrorehan.DominanceGamma;

/// <summary>
/// Holds the BTC dominance perpetual long and hedges it with the coins inside it: BTC short, the others long. The index divides by
/// coin prices, so it gains more when they fall than it loses when they rise. The hedge does not, and the difference is the profit.
/// </summary>
public sealed class DominanceGammaStrategy : Strategy<DominanceGammaConfig>
{
    private readonly Venue _venue;
    private readonly SortedDictionary<string, PriceHistory> _coins = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Instrument> _instruments = [];
    private readonly Dictionary<string, decimal> _lastClose = [];
    private readonly PriceHistory _index;
    private SortedDictionary<string, double> _weights = new(StringComparer.Ordinal);
    private decimal _size;
    private decimal _indexGoal;

    public DominanceGammaStrategy(DominanceGammaConfig config)
        : base(config)
    {
        _venue = new Venue(config.Venue);
        _index = new PriceHistory("INDEX", config);
    }

    protected override void OnStart()
    {
        SamplingRule hourly = CandleSeries.Parse("bx-candle:v2/X/X/hour/1/last/provider").Spec;
        foreach (Instrument instrument in Cache.Instruments(_venue).OrderBy(x => x.Id.Symbol.Value, StringComparer.Ordinal))
        {
            string symbol = instrument.Id.Symbol.Value;
            _instruments[symbol] = instrument;
            _coins[symbol] = new PriceHistory(symbol, Config);
            SubscribeBars(new CandleSeries(instrument.Id, hourly));
        }

        SubscribeBars(new CandleSeries(MarketKey.Parse(Config.IndexMarket), hourly));

        // One nanosecond past the hour, when the candles that end on the hour have arrived.
        long offset = (Config.EntryHour * UnixNanos.NanosPerHour) + 1;
        long first = (DayNumber(Config.FirstDay) * UnixNanos.NanosPerDay) + offset;
        long today = (Clock.Timestamp.Value / UnixNanos.NanosPerDay * UnixNanos.NanosPerDay) + offset;
        ScheduleDecision(Math.Max(first, today > Clock.Timestamp.Value ? today : today + UnixNanos.NanosPerDay));
    }

    protected override void OnBar(Bar bar)
    {
        int endHour = (int)(bar.CreatedTime.Value / UnixNanos.NanosPerHour);
        if (bar.CandleSeries.MarketKey.Venue == _venue)
        {
            string symbol = bar.CandleSeries.MarketKey.Symbol.Value;
            decimal typical = (bar.Open.Value + bar.High.Value + bar.Low.Value + bar.Close.Value) / 4m;
            _coins[symbol].Add(endHour, (double)bar.Close.Value, (double)(typical * bar.Volume.Value));
            _lastClose[symbol] = bar.Close.Value;
        }
        else
        {
            _index.Add(endHour, (double)bar.Close.Value, 0d);
        }
    }

    protected override void OnOrderRejected(OrderRejected e) => Log.LogError("Order rejected: {Event}", e);

    protected override void OnOrderDenied(OrderDenied e) => Log.LogError("Order denied: {Event}", e);

    private static int DayNumber(DateOnly date) => date.DayNumber - new DateOnly(1970, 1, 1).DayNumber;

    private void ScheduleDecision(long time) => SetTimeAlert($"decide-{time / UnixNanos.NanosPerDay}", new UnixNanos(time), e =>
    {
        ScheduleDecision(time + UnixNanos.NanosPerDay);
        Decide(time);
    });

    /// <summary>Once a day: new weights if they are due, and the size every leg should have.</summary>
    private void Decide(long time)
    {
        if (Equity() is not { } equity || equity <= 0m)
        {
            return;
        }

        int day = (int)(time / UnixNanos.NanosPerDay);
        if (_weights.Count == 0 || (day - DayNumber(Config.FirstDay)) % Config.FitEveryDays == 0)
        {
            IEnumerable<PriceHistory> coins = _coins.Values.Where(x => x.Symbol != Config.IndexContract && x.Symbol != Config.Numerator);
            _weights = IndexWeights.Recover(_index, _coins[Config.Numerator], coins, day, Config) ?? _weights;
        }

        if (_weights.Count == 0)
        {
            return;
        }

        _size = equity * Config.Exposure;
        decimal held = Held().GetValueOrDefault(Config.IndexContract);
        if (day >= DayNumber(Config.LastDay))
        {
            _indexGoal = 0m;
        }
        else if (Math.Abs(_size - (held * _lastClose[Config.IndexContract])) > Config.Band * _size)
        {
            _indexGoal = _instruments[Config.IndexContract].MakeQuantity(_size / _lastClose[Config.IndexContract]).Value;
        }
        else
        {
            _indexGoal = held;
        }

        Work(time);
    }

    /// <summary>
    /// Sends the orders. The index contract trades little, so its order can need several hours. Until it is filled this runs again
    /// every hour, and the hedge is only as large as the part of the index position that exists.
    /// </summary>
    private void Work(long time)
    {
        Dictionary<string, decimal> held = Held();
        decimal index = held.GetValueOrDefault(Config.IndexContract);
        decimal share = index * _lastClose[Config.IndexContract] / _size;
        if (_indexGoal > 0m && share >= Config.FullFrom)
        {
            share = 1m;
        }

        Dictionary<string, decimal> targets = _weights.ToDictionary(x => x.Key, x => _size * share * (decimal)x.Value);
        targets[Config.Numerator] = -targets.Values.Sum();
        Trade(Config.IndexContract, _indexGoal - index, closing: _indexGoal == 0m);
        long hour = time / UnixNanos.NanosPerHour;
        foreach (string symbol in held.Keys.Union(targets.Keys).Where(x => x != Config.IndexContract).Order(StringComparer.Ordinal))
        {
            Rebalance(symbol, held.GetValueOrDefault(symbol), targets.GetValueOrDefault(symbol), gone: _coins[symbol].LastHour <= hour - 24);
        }

        if (index != _indexGoal)
        {
            long next = time + UnixNanos.NanosPerHour;
            if (next % UnixNanos.NanosPerDay != (Config.EntryHour * UnixNanos.NanosPerHour) + 1)
            {
                SetTimeAlert($"work-{hour + 1}", new UnixNanos(next), e => Work(next));
            }
        }
    }

    private void Rebalance(string symbol, decimal held, decimal target, bool gone)
    {
        // Delisted: no candle will open again, so a plain market order leaves inside the last one.
        if (gone || target == 0m)
        {
            Trade(symbol, -held, closing: true, gone);
            return;
        }

        decimal price = _lastClose[symbol];
        decimal change = target - (held * price);
        if (Math.Abs(change) > Config.Band * Math.Max(Math.Abs(target), Config.BandFloor * _size))
        {
            Trade(symbol, change / price, closing: false);
        }
    }

    private void Trade(string symbol, decimal change, bool closing, bool gone = false)
    {
        Instrument instrument = _instruments[symbol];
        Quantity quantity = instrument.MakeQuantity(Math.Abs(change), roundDown: !closing);
        if (quantity.IsZero)
        {
            return;
        }

        OrderSide side = change > 0m ? OrderSide.Buy : OrderSide.Sell;
        SubmitOrder(gone
            ? OrderFactory.Market(instrument.Id, side, quantity)
            : OrderFactory.MarketToLimit(instrument.Id, side, quantity, TimeInForce.AtTheOpen));
    }

    private Dictionary<string, decimal> Held() => Cache.PositionsOpen(_venue, strategyId: StrategyId)
        .GroupBy(x => x.MarketKey.Symbol.Value)
        .ToDictionary(x => x.Key, x => x.Sum(position => position.SignedQuantity));

    private decimal? Equity()
    {
        Money? balance = Portfolio.Account(_venue)?.BalanceTotal(Currencies.USDT);
        return balance is { } total
            ? total.Amount + (Portfolio.UnrealizedPnls(_venue).TryGetValue(Currencies.USDT, out Money open) ? open.Amount : 0m)
            : null;
    }
}
