using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Astrorehan.HardToHedge;

/// <summary>
/// Watches futures on an index of many coins. Nobody can hedge them with a single order, so an impatient buyer or seller moves them away
/// from the value of the index. The strategy then takes the other side and waits until price and value are back at their normal distance.
/// </summary>
public sealed class HardToHedgeStrategy : Strategy<HardToHedgeConfig>
{
    private readonly Dictionary<string, Contract> _contracts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _lastDays;
    private long _scheduled;

    public HardToHedgeStrategy(HardToHedgeConfig config)
        : base(config) => _lastDays = config.LastDays.Select(x => x.Split(' ')).ToDictionary(
            x => x[0],
            x => (long)(DateOnly.ParseExact(x[1], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).DayNumber - new DateOnly(1970, 1, 1).DayNumber),
            StringComparer.Ordinal);

    protected override void OnStart()
    {
        SamplingRule minutes = CandleSeries.Parse("bx-candle:v2/X/X/minute/1/last/provider").Spec;
        Dictionary<string, Instrument> indexes = Cache.Instruments(new Venue(Config.IndexVenue)).ToDictionary(x => x.Id.Symbol.Value);
        foreach (Instrument instrument in Cache.Instruments(new Venue(Config.Venue)).OrderBy(x => x.Id.Symbol.Value, StringComparer.Ordinal))
        {
            if (indexes.TryGetValue(instrument.Id.Symbol.Value, out Instrument? index))
            {
                long lastDay = _lastDays.GetValueOrDefault(instrument.Id.Symbol.Value, long.MaxValue);
                _contracts.Add(instrument.Id.Symbol.Value, new Contract(instrument, new GapHistory(Config.MedianMinutes, Config.MedianNeeded), lastDay));
                SubscribeBars(new CandleSeries(instrument.Id, minutes));
                SubscribeBars(new CandleSeries(index.Id, minutes));
            }
        }
    }

    protected override void OnBar(Bar bar)
    {
        MarketKey key = bar.CandleSeries.MarketKey;
        Contract contract = _contracts[key.Symbol.Value];
        long minute = bar.CreatedTime.Value / UnixNanos.NanosPerMinute;
        if (key.Venue.Value == Config.IndexVenue)
        {
            contract.Index = bar.Close.Value;
            contract.IndexMinute = minute;
        }
        else if (bar.Volume.Value > 0m)
        {
            contract.Price = bar.Close.Value;
            contract.PriceMinute = minute;
        }

        if (_scheduled != minute)
        {
            // One nanosecond later the other candles of this minute have arrived too.
            _scheduled = minute;
            SetTimeAlert($"minute-{minute}", new UnixNanos((minute * UnixNanos.NanosPerMinute) + 1), e => Decide(minute));
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        Contract contract = _contracts[e.MarketKey.Symbol.Value];
        contract.Held += e.OrderSide == OrderSide.Buy ? e.LastQty.Value : -e.LastQty.Value;
    }

    protected override void OnOrderRejected(OrderRejected e) => Log.LogError("Order rejected: {Event}", e);

    protected override void OnOrderDenied(OrderDenied e) => Log.LogError("Order denied: {Event}", e);

    private void Decide(long minute)
    {
        foreach (Contract contract in _contracts.Values)
        {
            double? distance = Distance(contract, minute);
            if (contract.Side != 0 && contract.Goal == 0m && contract.Held == 0m)
            {
                contract.Side = 0;
            }

            if (contract.Side == 0)
            {
                if (distance is { } z && Math.Abs(z) >= Config.Entry && (minute - 1) / (24 * 60) < contract.LastDay)
                {
                    contract.Side = z > 0d ? -1 : 1;
                    contract.Opened = minute;
                    contract.Goal = contract.Side * contract.Instrument.MakeQuantity(Config.Position / contract.Price).Value;
                }
            }
            else if (contract.Goal != 0m && (distance * contract.Side >= 0d || minute - contract.Opened >= Config.MaximumMinutes))
            {
                // An opening order that still waits for somebody to trade is no longer wanted.
                contract.Goal = 0m;
                CancelAllOrders(contract.Instrument.Id);
            }

            Work(contract);
        }
    }

    /// <summary>How far the contract is from the index, compared with the minutes before. Nothing when one of the prices is missing or old.</summary>
    private double? Distance(Contract contract, long minute)
    {
        if (contract.IndexMinute != minute || contract.Index <= 0m || minute - contract.PriceMinute > Config.StaleMinutes)
        {
            return null;
        }

        double gap = Math.Log((double)(contract.Price / contract.Index));
        double? distance = gap - contract.Gaps.MedianBefore(minute);
        contract.Gaps.Add(minute, gap);
        return distance;
    }

    /// <summary>A market order for the opening price of the next minute. What does not fill there expires and is sent again a minute later.</summary>
    private void Work(Contract contract)
    {
        MarketKey key = contract.Instrument.Id;
        decimal change = contract.Goal - contract.Held;
        if (change != 0m && Cache.OrdersOpen(key.Venue, key).Count == 0)
        {
            OrderSide side = change > 0m ? OrderSide.Buy : OrderSide.Sell;
            SubmitOrder(OrderFactory.MarketToLimit(key, side, contract.Instrument.MakeQuantity(Math.Abs(change)), TimeInForce.AtTheOpen));
        }
    }

    private sealed class Contract(Instrument instrument, GapHistory gaps, long lastDay)
    {
        public Instrument Instrument { get; } = instrument;

        public GapHistory Gaps { get; } = gaps;

        /// <summary>Counted from 1 January 1970.</summary>
        public long LastDay { get; } = lastDay;

        /// <summary>Price of the last trade, and the minute it belongs to.</summary>
        public decimal Price { get; set; }

        public long PriceMinute { get; set; }

        public decimal Index { get; set; }

        public long IndexMinute { get; set; }

        /// <summary>1 after buying, -1 after selling, 0 without a trade.</summary>
        public int Side { get; set; }

        public long Opened { get; set; }

        public decimal Goal { get; set; }

        public decimal Held { get; set; }
    }
}
