// SPDX-License-Identifier: Apache-2.0
using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202.KrakenMomentum;

public sealed class KrakenHourlyFundingStrategy : Strategy<KrakenHourlyFundingConfig>
{
    private const long Hour = UnixNanos.NanosPerHour;
    private const int Week = 168;
    private const int TrendBars = Week / 4;
    private const string StateKey = "kraken-hourly-v1";
    private static readonly CandleSeries Series = CandleSeries.Parse("bx-candle:v2/KRAKEN/PF_XBTUSD/hour/1/last/provider");
    private static readonly MarketKey Market = Series.MarketKey;
    private History _history = new();

    public KrakenHourlyFundingStrategy(KrakenHourlyFundingConfig config) : base(config) => config.Validate();

    private int Capacity => Math.Max(TrendBars, Math.Max(Config.BreakoutBars, Config.AtrBars));
    private Instrument Contract => Cache.Instrument(Market)!;
    private Position? Position => Cache.PositionsOpen(marketKey: Market, strategyId: StrategyId).SingleOrDefault();
    private bool InFlight => Cache.OrdersInflight(marketKey: Market, strategyId: StrategyId).Count != 0;

    protected override void OnStart()
    {
        if (Contract is not CryptoPerpetual { IsInverse: false, SettlementCurrency.Code: "USD" } ||
            Contract.Multiplier.Value != 1m || Cache.AccountForVenue(Market.Venue) is not MarginAccount)
        {
            throw new InvalidOperationException("PF_XBTUSD requires a linear USD perpetual and a Kraken margin account.");
        }

        SubscribeBars(Series);
        SubscribeFundingRates(Market);
    }

    protected override void OnStop()
    {
        UnsubscribeBars(Series);
        UnsubscribeFundingRates(Market);
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        long t = update.EventTime.Value;
        History h = _history;
        if (update.MarketKey != Market || t <= h.FundingTime || t % Hour != 0)
        {
            return;
        }

        if (t - h.FundingTime != Hour)
        {
            h.Rates.Clear();
        }

        h.FundingTime = t;
        h.Updates++;
        h.Rates.Enqueue(update.Rate);
        if (h.Rates.Count > Week)
        {
            h.Rates.Dequeue();
        }

        if (h.BarTime == t)
        {
            Evaluate(t);
        }
    }

    protected override void OnBar(Bar bar)
    {
        long t = bar.EventTime.Value;
        History h = _history;
        if (bar.CandleSeries != Series || bar.IsRevision || t <= h.BarTime)
        {
            return;
        }

        decimal high = bar.High.Value, low = bar.Low.Value, close = bar.Close.Value;
        if (t % Hour != 0 || low <= 0m || low > Math.Min(bar.Open.Value, close) || high < Math.Max(bar.Open.Value, close))
        {
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"Invalid hourly candle at {t}."));
        }

        if (t - h.BarTime != Hour)
        {
            h.Blocks.Clear();
            h.Partial = null;
            h.Atr = 0m;
        }

        h.BarTime = t;
        h.Close = close;
        h.Signal = 0;
        // The hour ending at 01:00 belongs to the block closing at 04:00. Discard partial leading blocks.
        if (t / Hour % 4 == 1)
        {
            h.Partial = new Range(high, low);
        }
        else if (h.Partial is { } part)
        {
            h.Partial = new Range(Math.Max(high, part.High), Math.Min(low, part.Low));
            if (t % (4 * Hour) == 0)
            {
                FinishBlock(h.Partial);
                h.Partial = null;
            }
        }

        // Either callback can complete the pair. In the supplied run the bar matches resting stops,
        // then the venue books the surviving holding's funding before any new discretionary order.
        if (h.FundingTime == t)
        {
            Evaluate(t);
        }
        else if (t - h.FundingTime > 2 * Hour && Position is { } stale)
        {
            Flatten(stale, "STALE");
        }
    }

    private void FinishBlock(Range range)
    {
        History h = _history;
        List<Block> prior = h.Blocks;
        decimal previous = prior.Count == 0 ? h.Close : prior[^1].Close;
        decimal tr = Math.Max(range.High, previous) - Math.Min(range.Low, previous);

        if (prior.Count == Capacity)
        {
            // Exclude the signal candle from both channel boundaries and the volatility estimate.
            h.Atr = prior.TakeLast(Config.AtrBars).Average(b => b.TrueRange);
            decimal volatility = h.Atr / h.Close;
            decimal move = h.Close - prior[^TrendBars].Close;
            if (volatility >= Config.MinAtrFraction && volatility <= Config.MaxAtrFraction &&
                Math.Abs(move) >= 2m * h.Atr)
            {
                var channel = prior.TakeLast(Config.BreakoutBars);
                if (move > 0m && h.Close > channel.Max(b => b.High))
                {
                    h.Signal = 1;
                }
                else if (move < 0m && h.Close < channel.Min(b => b.Low))
                {
                    h.Signal = -1;
                }
            }

            prior.RemoveAt(0);
        }

        prior.Add(new Block(range.High, range.Low, h.Close, tr));
    }

    private readonly record struct Flow(decimal Day, decimal WeekMean, decimal Recent, decimal Velocity)
    {
        public static Flow Measure(Queue<decimal> rates)
        {
            decimal recent = rates.TakeLast(6).Average();
            decimal previous = rates.TakeLast(12).Take(6).Average();
            return new Flow(rates.TakeLast(24).Average(), rates.Average(), recent, recent - previous);
        }
    }

    private void Evaluate(long time)
    {
        History h = _history;
        Position? held = Position;
        Account account = Cache.AccountForVenue(Market.Venue)!;
        decimal cash = account.BalanceTotal(Contract.SettlementCurrency)?.Amount
            ?? throw new InvalidOperationException("Missing USD collateral.");
        decimal equity = cash + (held?.UnrealizedPnl(Contract.MakePrice(h.Close)).Amount ?? 0m);
        h.Peak = Math.Max(h.Peak, equity);
        h.Halted |= equity <= h.Peak * (1m - Config.DrawdownLimit);

        if (h.Halted || Config.FlatAt is { } end && time >= end.Value || h.Rates.Count != Week || h.Atr <= 0m)
        {
            if (held != null)
            {
                Flatten(held, h.Halted ? "DRAWDOWN" : "WINDOW");
            }
            return;
        }

        Flow flow = Flow.Measure(h.Rates);
        bool hot = Math.Max(Math.Abs(flow.Recent), Math.Abs(h.Rates.Last())) >= Config.HotHourlyRate;
        if (held != null)
        {
            int side = held.IsLong ? 1 : -1;
            bool reversing = side * flow.Velocity <= -Config.ReversalRate ||
                side * (flow.Recent - flow.WeekMean) <= -Config.ReversalRate;
            Trail(held, side, hot || reversing);
            return;
        }

        int signal = h.Signal;
        if (signal == 0 || hot || time < h.NextEntry || signal * (flow.Day - flow.WeekMean) <= 0m ||
            signal * flow.Velocity <= 0m || signal * (flow.Recent - flow.WeekMean) <= 0m ||
            InFlight || Cache.OrdersOpenCount(marketKey: Market, strategyId: StrategyId) != 0)
        {
            return;
        }

        decimal free = account.BalanceFree(Contract.SettlementCurrency)?.Amount ?? 0m;
        Enter(signal, Math.Min(equity, free));
    }

    private decimal Distance(decimal multiple)
    {
        decimal tick = Contract.PriceIncrement.Value;
        return Math.Ceiling(_history.Atr * multiple / tick) * tick;
    }

    private void Enter(int signal, decimal budget)
    {
        decimal tick = Contract.PriceIncrement.Value;
        decimal upper = _history.Close + tick;
        decimal loss = Distance(Config.StopAtr);
        if (budget <= 0m || loss <= tick || loss + tick >= _history.Close)
        {
            return;
        }

        // Allow two adverse ticks and both taker commissions before rounding down to the contract step.
        decimal perUnit = loss + 2m * tick + Contract.TakerFee * (2m * upper + loss + tick);
        decimal size = Math.Min(budget * Config.RiskFraction / perUnit, budget * Config.NotionalCap / upper);
        Quantity units = Contract.MakeQuantity(Math.Min(size, Contract.MaxQuantity?.Value ?? size), roundDown: true);
        if (units.IsZero || units.Value < (Contract.MinQuantity?.Value ?? 0m))
        {
            return;
        }

        _history.InitialRisk = loss;
        SubmitOrder(OrderFactory.Market(Market, signal > 0 ? OrderSide.Buy : OrderSide.Sell, units,
            TimeInForce.Ioc, tags: ["MOMENTUM"]));
    }

    protected override void OnPositionOpened(PositionOpened e)
    {
        History h = _history;
        int side = e.Side == PositionSide.Long ? 1 : -1;
        Price price = Contract.MakePrice(e.AvgPxOpen - side * h.InitialRisk);
        Order stop = OrderFactory.StopMarket(Market, e.Side.ClosingSide(), e.Quantity, price,
            reduceOnly: true, tags: ["TRAIL"]);
        h.Trade = new Protection(e.OpeningOrderId, stop.ClientOrderId, e.AvgPxOpen, price.Value, false);
        SubmitOrder(stop, e.PositionId);
    }

    protected override void OnPositionChanged(PositionChanged e)
    {
        if (_history.Trade is { } trade && Cache.Order(trade.Stop) is { IsOpen: true, IsPending: false } order &&
            e.Quantity.Value > order.LeavesQuantity.Value)
        {
            ModifyOrder(order, quantity: e.Quantity);
        }
    }

    protected override void OnOrderEvent(OrderEvent e)
    {
        if (_history.Trade?.Stop == e.ClientOrderId &&
            e is OrderDenied or OrderRejected or OrderExpired or OrderCanceled or OrderModifyRejected &&
            Position is { } exposed)
        {
            Flatten(exposed, "PROTECTION");
        }
    }

    private void Trail(Position held, int side, bool stress)
    {
        History h = _history;
        if (h.Exit != null || h.Trade is not { } trade || trade.Entry != held.OpeningOrderId ||
            Cache.Order(trade.Stop) is not { IsOpen: true, IsReduceOnly: true, Type: OrderType.StopMarket } stop ||
            stop.Side != held.Side.ClosingSide() || stop.TriggerPrice?.Value != trade.Trigger ||
            stop.LeavesQuantity != held.Quantity)
        {
            Flatten(held, h.Exit ?? "PROTECTION");
            return;
        }

        if (stress && !trade.Tight)
        {
            h.Tightened++;
        }

        // Once stressed, keep the tighter multiple until flat. A wider ATR can never loosen a resting stop.
        bool tight = stress || trade.Tight;
        decimal best = side * Math.Max(side * trade.Best, side * h.Close);
        decimal candidate = best - side * Distance(tight ? Config.TightTrailAtr : Config.TrailAtr);
        h.Trade = trade with { Tight = tight, Best = best };
        if (side * (candidate - trade.Trigger) <= 0m || stop.IsPending)
        {
            return;
        }

        if (side * (h.Close - candidate) <= 0m)
        {
            Flatten(held, "TRAIL_CROSSED");
            return;
        }

        h.Trade = h.Trade with { Trigger = candidate };
        ModifyOrder(stop, triggerPrice: Contract.MakePrice(candidate));
    }

    private void Flatten(Position held, string reason)
    {
        _history.Exit = reason;
        if (!InFlight)
        {
            // Keep protection in force until the position closes. Retry a remaining IOC balance on the next pair.
            ClosePosition(held, tags: [reason], timeInForce: TimeInForce.Ioc);
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        History h = _history;
        h.Trade = null;
        h.Exit = null;
        h.InitialRisk = 0m;
        h.NextEntry = e.EventTime.Value + 4 * Hour;
        h.Closed++;
        foreach (Order order in Cache.OrdersOpen(marketKey: Market, strategyId: StrategyId)
            .Where(o => o.Type == OrderType.StopMarket).ToArray())
        {
            CancelOrder(order);
        }
    }

    private sealed record Range(decimal High, decimal Low);
    private sealed record Block(decimal High, decimal Low, decimal Close, decimal TrueRange);
    private sealed record Protection(ClientOrderId Entry, ClientOrderId Stop, decimal Best, decimal Trigger, bool Tight);

    private sealed class History
    {
        public long FundingTime { get; set; }
        public int Updates { get; set; }
        public Queue<decimal> Rates { get; init; } = new();
        public long BarTime { get; set; }
        public decimal Close { get; set; }
        public Range? Partial { get; set; }
        public List<Block> Blocks { get; init; } = [];
        public decimal Atr { get; set; }
        public int Signal { get; set; }
        public decimal Peak { get; set; }
        public bool Halted { get; set; }
        public long NextEntry { get; set; }
        public decimal InitialRisk { get; set; }
        public Protection? Trade { get; set; }
        public string? Exit { get; set; }
        public int Tightened { get; set; }
        public int Closed { get; set; }
    }

    protected override IDictionary<string, byte[]> OnSave() => new Dictionary<string, byte[]>(StringComparer.Ordinal)
    {
        [StateKey] = JsonSerializer.SerializeToUtf8Bytes(_history, BytexJson.Options),
        ["config"] = JsonSerializer.SerializeToUtf8Bytes(Config, BytexJson.Options),
    };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (!state.TryGetValue(StateKey, out byte[]? data) || !state.TryGetValue("config", out byte[]? config) ||
            !config.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(Config, BytexJson.Options)))
        {
            throw new InvalidDataException("Incompatible Kraken strategy state or settings.");
        }

        History h = JsonSerializer.Deserialize<History>(data, BytexJson.Strict) ?? throw new JsonException();
        if (h.FundingTime % Hour != 0 || h.BarTime % Hour != 0 || h.Rates == null || h.Rates.Count > Week ||
            h.Updates < h.Rates.Count || h.Blocks == null || h.Blocks.Count > Capacity ||
            h.Blocks.Any(b => b.Low <= 0m || b.Close < b.Low || b.Close > b.High || b.TrueRange < b.High - b.Low) ||
            h.Partial is { } part && (part.Low <= 0m || part.High < part.Low || h.BarTime % (4 * Hour) == 0) ||
            h.Signal is < -1 or > 1 || h.Atr < 0m || h.Peak < 0m || h.InitialRisk < 0m ||
            h.Trade is { } trade && (trade.Trigger <= 0m || trade.Best <= 0m || h.InitialRisk <= 0m))
        {
            throw new InvalidDataException("Invalid Kraken funding, candle or protection state.");
        }

        _history = h;
    }

    protected override void OnReset()
    {
        base.OnReset();
        _history = new History();
    }
}
