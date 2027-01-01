using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Astrorehan.CrowdedLongs;

/// <summary>
/// Sells short the perpetuals whose traders are unusually long and buys those where they are unusually few, in equal amounts.
/// </summary>
public sealed class CrowdedLongsStrategy : Strategy<CrowdedLongsConfig>
{
    private readonly Venue _venue;
    private readonly SortedDictionary<string, CoinHistory> _coins = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Instrument> _instruments = [];
    private readonly Dictionary<string, int> _lastDay = [];
    private readonly Dictionary<string, decimal> _lastClose = [];
    private readonly Dictionary<string, decimal>[] _slices;

    public CrowdedLongsStrategy(CrowdedLongsConfig config)
        : base(config)
    {
        _venue = new Venue(config.Venue);
        _slices = [.. Enumerable.Range(0, config.HoldingDays).Select(_ => new Dictionary<string, decimal>())];
    }

    protected override void OnStart()
    {
        SamplingRule hourly = CandleSeries.Parse("bx-candle:v2/X/X/hour/1/last/provider").Spec;
        SamplingRule daily = CandleSeries.Parse("bx-candle:v2/X/X/day/1/last/provider").Spec;
        foreach (Instrument instrument in Cache.Instruments(_venue).OrderBy(x => x.Id.Symbol.Value, StringComparer.Ordinal))
        {
            string symbol = instrument.Id.Symbol.Value;
            _instruments[symbol] = instrument;
            _coins[symbol] = new CoinHistory(symbol);
            SubscribeBars(new CandleSeries(instrument.Id, daily));
            SubscribeBars(new CandleSeries(instrument.Id, hourly));
        }

        foreach (Instrument ratio in Cache.Instruments(new Venue(Config.CrowdVenue)))
        {
            SubscribeBars(new CandleSeries(ratio.Id, daily));
        }

        // One nanosecond past the hour, so the order cannot reach a candle that opened before it was sent.
        long firstDecision = ((DayNumber(Config.FirstDay) + 1L) * UnixNanos.NanosPerDay) + (Config.EntryHour * UnixNanos.NanosPerHour) + 1;
        ScheduleDecision(Math.Max(firstDecision, NextDecision(Clock.Timestamp.Value)));
    }

    protected override void OnBar(Bar bar)
    {
        string symbol = bar.CandleSeries.MarketKey.Symbol.Value;
        int day = ClosedDay(bar.CreatedTime);
        if (bar.CandleSeries.MarketKey.Venue == _venue)
        {
            // Hourly candles are only there to fill orders. Decisions read finished days.
            if (bar.CandleSeries.Spec.Aggregation == SamplingMethod.Day)
            {
                decimal typical = (bar.Open.Value + bar.High.Value + bar.Low.Value + bar.Close.Value) / 4m;
                _coins[symbol].AddDay(day, (double)bar.Close.Value, (double)(typical * bar.Volume.Value));
                _lastDay[symbol] = day;
                _lastClose[symbol] = bar.Close.Value;
            }
        }
        else
        {
            // One candle carries both ratios of a coin. Zero means Binance published none that day.
            _coins[symbol].AddRatio(CrowdRatio.TopTraderPositions, day, (double)bar.Open.Value);
            _coins[symbol].AddRatio(CrowdRatio.Accounts, day, (double)bar.Close.Value);
        }
    }

    protected override void OnOrderRejected(OrderRejected e) => Log.LogError("Order rejected: {Event}", e);

    protected override void OnOrderDenied(OrderDenied e) => Log.LogError("Order denied: {Event}", e);

    protected override void OnStop()
    {
        CancelLeftovers();
    }

    private void CancelLeftovers()
    {
        foreach (Order order in Cache.OrdersOpen(strategyId: StrategyId))
        {
            CancelOrder(order);
        }
    }

    /// <summary>The UTC day that a candle closing at this instant belongs to. Midnight closes the day before it.</summary>
    internal static int ClosedDay(UnixNanos time) => (int)((time.Value - 1) / UnixNanos.NanosPerDay);

    private static int DayNumber(DateOnly date) => date.DayNumber - new DateOnly(1970, 1, 1).DayNumber;

    private long NextDecision(long now)
    {
        long offset = (Config.EntryHour * UnixNanos.NanosPerHour) + 1;
        long today = (now / UnixNanos.NanosPerDay * UnixNanos.NanosPerDay) + offset;
        return today > now ? today : today + UnixNanos.NanosPerDay;
    }

    private void ScheduleDecision(long time) => SetTimeAlert($"decide-{time / UnixNanos.NanosPerDay}", new UnixNanos(time), e =>
    {
        ScheduleDecision(time + UnixNanos.NanosPerDay);
        Decide(new UnixNanos(time));
    });

    private void Decide(UnixNanos now)
    {
        if (Equity() is not { } equity || equity <= 0m)
        {
            return;
        }

        // Whatever yesterday's orders could not fill is judged again below.
        CancelLeftovers();

        int day = (int)(now.Value / UnixNanos.NanosPerDay) - 1;
        if (day >= DayNumber(Config.LastDay))
        {
            foreach (Dictionary<string, decimal> each in _slices)
            {
                each.Clear();
            }

            RebalanceAll(day);
            return;
        }

        Dictionary<string, decimal> slice = _slices[day % _slices.Length];
        slice.Clear();
        decimal budget = equity * Config.ExposurePerSide / _slices.Length;
        foreach ((string symbol, double weight) in Ranking.Weights(_coins.Values, day, Config))
        {
            slice[symbol] = budget * (decimal)weight / _lastClose[symbol];
        }

        RebalanceAll(day);
    }

    private void RebalanceAll(int day)
    {
        Dictionary<string, decimal> held = Cache.PositionsOpen(_venue, strategyId: StrategyId)
            .GroupBy(x => x.MarketKey.Symbol.Value)
            .ToDictionary(x => x.Key, x => x.Sum(position => position.SignedQuantity));
        foreach (string symbol in held.Keys.Concat(_slices.SelectMany(x => x.Keys)).Distinct().Order(StringComparer.Ordinal))
        {
            Rebalance(symbol, held.GetValueOrDefault(symbol), day);
        }
    }

    private void Rebalance(string symbol, decimal held, int day)
    {
        Instrument instrument = _instruments[symbol];
        bool stopped = _lastDay.TryGetValue(symbol, out int last) && last < day;
        if (stopped)
        {
            // Delisted: no candle will open again, so a plain market order leaves inside the last one.
            foreach (Dictionary<string, decimal> slice in _slices)
            {
                slice.Remove(symbol);
            }
        }

        decimal target = _slices.Sum(slice => slice.GetValueOrDefault(symbol));
        decimal change = target - held;
        Quantity quantity = instrument.MakeQuantity(Math.Abs(change), roundDown: target != 0m);
        if (quantity.IsZero)
        {
            return;
        }

        OrderSide side = change > 0m ? OrderSide.Buy : OrderSide.Sell;
        Order order = stopped
            ? OrderFactory.Market(instrument.Id, side, quantity)
            : OrderFactory.MarketToLimit(instrument.Id, side, quantity, TimeInForce.AtTheOpen);
        SubmitOrder(order);
    }

    private decimal? Equity()
    {
        Money? balance = Portfolio.Account(_venue)?.BalanceTotal(Currencies.USDT);
        return balance is { } total
            ? total.Amount + (Portfolio.UnrealizedPnls(_venue).TryGetValue(Currencies.USDT, out Money open) ? open.Amount : 0m)
            : null;
    }
}
