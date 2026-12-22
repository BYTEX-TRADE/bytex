using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace FixedForFloating;

public enum ExecutionStyle
{
    /// <summary>Market-to-limit orders that take the opening price of the next hour.</summary>
    NextOpen,

    /// <summary>Plain market orders at the close of the hour, which the simulator fills halfway to the bar's extreme.</summary>
    Market,
}

public sealed record FixedForFloatingConfig : StrategyConfig
{
    /// <summary>The perpetuals to trade. Their dated futures are found among the instruments of the run.</summary>
    public required IReadOnlyList<MarketKey> Perpetuals { get; init; }

    // The swap rule.
    public int DecisionHourUtc { get; init; } = 1;

    public int FundingLookbackDays { get; init; } = 14;

    public decimal FundingHalfLifeDays { get; init; } = 14m;

    /// <summary>The interest component of the exchange's funding formula: 0.01% every 8 hours, as an annual rate.</summary>
    public decimal NeutralFundingRate { get; init; } = 0.1095m;

    /// <summary>Fee plus slippage assumed for one fill, as a fraction of its value.</summary>
    public decimal CostPerFill { get; init; } = 0.001m;

    /// <summary>Expected carry a new or rolled swap must show on top of the fills still to be paid.</summary>
    public decimal EntryHurdle { get; init; } = 0.005m;

    /// <summary>Expected carry against the position at which it is closed early: one round trip.</summary>
    public decimal ExitBand { get; init; } = 0.004m;

    public bool AllowPayFloating { get; init; }

    public int MinDaysToEnter { get; init; } = 21;

    public int ExitDaysBeforeExpiry { get; init; } = 3;

    // Size and risk.
    public decimal LegFraction { get; init; } = 0.5m;

    public decimal MaxLegFraction { get; init; } = 0.75m;

    public decimal SwapStop { get; init; } = 0.03m;

    public decimal MaxDrawdown { get; init; } = 0.10m;

    public int CoolOffDays { get; init; } = 14;

    public int MaxUnmatchedHours { get; init; } = 6;

    // Execution.
    public ExecutionStyle Execution { get; init; } = ExecutionStyle.NextOpen;

    /// <summary>Most of a dated future's average hourly volume to trade in one hour.</summary>
    public decimal VolumeShare { get; init; } = 0.05m;

    /// <summary>
    /// Most to trade in one coin in one hour, as a share of equity. Both legs are ordered together, so this is also
    /// the most that can be left unhedged if one of them does not fill.
    /// </summary>
    public decimal MaxClipFraction { get; init; } = 0.1m;

    public decimal MinOrderNotional { get; init; } = 100m;
}

/// <summary>
/// Swaps the fixed rate in a quarterly future's premium for the perpetual's floating funding rate, or stays flat.
/// Once a day the rule picks a swap; every hour the book works towards it and the risk checks run.
/// </summary>
public sealed class FixedForFloatingStrategy : Strategy<FixedForFloatingConfig>
{
    private const int HoursPerDay = 24;

    /// <summary>The simulator does not settle an expired future, so nothing may be held into the last day.</summary>
    private const decimal LastDay = 1m;

    /// <summary>Share of one leg that may stay unhedged between two hours without being treated as a broken leg.</summary>
    private const decimal UnmatchedTolerance = 0.1m;

    private readonly SwapRule _rule;
    private readonly Dictionary<MarketKey, Market> _markets = [];
    private decimal _peakEquity;
    private bool _halted;

    public FixedForFloatingStrategy(FixedForFloatingConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.DecisionHourUtc, HoursPerDay - 1);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.FundingLookbackDays);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.FundingHalfLifeDays);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.ExitDaysBeforeExpiry, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MaxLegFraction, config.LegFraction);
        _rule = new SwapRule(config);
    }

    protected override void OnStart()
    {
        foreach (MarketKey key in Config.Perpetuals)
        {
            if (Cache.Instrument(key) is not CryptoPerpetual perpetual)
            {
                Log.LogError("{Perpetual} is not a perpetual in this run; it will not be traded", key);
                continue;
            }

            Market market = new(perpetual, Config.FundingLookbackDays);
            _markets[key] = market;
            foreach (CryptoFuture future in Cache.Instruments(key.Venue).OfType<CryptoFuture>()
                .Where(f => f.Underlying == perpetual.BaseCurrency).OrderBy(f => f.Expiration))
            {
                market.Dated[future.Id] = future;
                _markets[future.Id] = market;
                SubscribeBars(HourlyBars(future.Id));
            }

            SubscribeBars(HourlyBars(key));
            SubscribeFundingRates(key);
        }
    }

    protected override void OnReset()
    {
        _markets.Clear();
        _peakEquity = 0m;
        _halted = false;
    }

    public static CandleSeries HourlyBars(MarketKey key) => new(key, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (_markets.TryGetValue(update.MarketKey, out Market? market))
        {
            market.Funding.Add(update.EventTime, update.Rate);
            if (market.Book.PerpetualPosition != 0m)
            {
                market.Book.ApplyFunding(update.Rate, market.Mark(update.MarketKey));
            }
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (_markets.TryGetValue(e.MarketKey, out Market? market))
        {
            decimal quantity = e.IsBuy ? e.LastQty.Value : -e.LastQty.Value;
            market.Book.ApplyFill(e.MarketKey, quantity, e.LastPx.Value, e.Commission.Amount);
        }
    }

    protected override void OnOrderDenied(OrderDenied e) =>
        Log.LogWarning("Order {Order} on {Instrument} denied: {Reason}", e.ClientOrderId, e.MarketKey, e.Reason);

    protected override void OnBar(Bar bar)
    {
        MarketKey key = bar.CandleSeries.MarketKey;
        Market market = _markets[key];
        market.Observe(bar);

        // The run lists the dated futures before the perpetual, so its bar is the last of the hour for this market. If
        // the order were wrong the futures' prices would be an hour old, Quotes would skip them and nothing would trade.
        if (key == market.Perpetual.Id)
        {
            OnHourClosed(market, bar.EventTime);
        }
    }

    private void OnHourClosed(Market market, UnixNanos now)
    {
        decimal equity = Equity(market.Perpetual);
        CheckRisk(market, now, equity);
        if (!_halted && now.ToDateTimeOffset().Hour == Config.DecisionHourUtc && now >= market.BlockedUntil)
        {
            Decide(market, now, equity);
        }

        Work(market, now, equity);
    }

    private void CheckRisk(Market market, UnixNanos now, decimal equity)
    {
        SwapBook book = market.Book;
        _peakEquity = Math.Max(_peakEquity, equity);
        if (!_halted && equity <= _peakEquity * (1m - Config.MaxDrawdown))
        {
            _halted = true;
            Log.LogWarning("Equity {Equity} is {Limit:P0} below its peak {Peak}: closing everything for good", equity, Config.MaxDrawdown, _peakEquity);
        }

        market.UnmatchedHours = Math.Abs(book.Unmatched) * market.Mark(market.Perpetual.Id) > UnmatchedTolerance * book.EntryNotional
            ? market.UnmatchedHours + 1
            : 0;

        if (book.IsFlat)
        {
            return;
        }

        string? reason =
            _halted ? "exit:drawdown"
            : book.Profit(market.Mark) <= -Config.SwapStop * book.EntryNotional ? "exit:stop"
            : market.UnmatchedHours >= Config.MaxUnmatchedHours ? "exit:broken-leg"
            : book.HeldContracts.Any(c => market.DaysToExpiry(c, now) <= LastDay) ? "exit:last-day"
            : null;
        if (reason is not null && book.Target is not null)
        {
            book.Aim(new Decision(null, reason), 0m, market.Mark);
            market.BlockedUntil = now + TimeSpan.FromDays(Config.CoolOffDays);
            Log.LogWarning("{Market}: {Reason}, profit {Profit}", market.Perpetual.Id, reason, book.Profit(market.Mark));
        }
    }

    private void Decide(Market market, UnixNanos now, decimal equity)
    {
        SwapBook book = market.Book;
        decimal price = market.Mark(market.Perpetual.Id);
        if (market.Funding.AnnualRate(now) is not { } trailing || (book.Target is null && !book.IsFlat))
        {
            return;
        }

        Swap? held = book.Target;
        decimal heldDays = held is null ? 0m : market.DaysToExpiry(held.Contract, now);
        Decision decision = _rule.Decide(held, heldDays, market.Quotes(now), price, trailing);
        bool tooLarge = book.Quantity * price > Config.MaxLegFraction * equity;
        if (decision.Target != held || tooLarge)
        {
            book.Aim(decision, market.Perpetual.MakeQuantity(Config.LegFraction * equity / price).Value, market.Mark);
            Log.LogInformation("{Market}: {Reason} {Swap}, trailing funding {Trailing:P2}", market.Perpetual.Id, decision.Reason, decision.Target, trailing);
        }
    }

    private void Work(Market market, UnixNanos now, decimal equity)
    {
        SwapBook book = market.Book;
        IReadOnlyList<Leg> orders = book.Plan(contract => Clip(market, contract, now, equity));
        foreach (Leg leg in orders)
        {
            Submit(book, leg, market.Mark(leg.Contract));
        }
    }

    /// <summary>The most of a dated future to trade this hour. Nothing if it did not just trade or still has an order.</summary>
    private decimal Clip(Market market, MarketKey contract, UnixNanos now, decimal equity)
    {
        if (!market.IsCurrent(contract, now) || Cache.OrdersOpenCount(marketKey: contract, strategyId: StrategyId) > 0)
        {
            return 0m;
        }

        decimal most = market.DaysToExpiry(contract, now) <= LastDay
            ? Math.Abs(market.Book.Position(contract))
            : Math.Min(market.AverageVolume(contract) * Config.VolumeShare, Config.MaxClipFraction * equity / market.Mark(contract));
        return market.Dated[contract].MakeQuantity(most).Value;
    }

    private void Submit(SwapBook book, Leg leg, decimal price)
    {
        Instrument instrument = Cache.Instrument(leg.Contract)!;
        Quantity quantity = instrument.MakeQuantity(Math.Abs(leg.Quantity));
        decimal position = book.Position(leg.Contract);
        bool reduces = Math.Sign(position) == -Math.Sign(leg.Quantity) && quantity.Value <= Math.Abs(position);
        bool closes = reduces && quantity.Value == Math.Abs(position);
        if (quantity.IsZero || (!closes && quantity.Value * price < Config.MinOrderNotional))
        {
            return;
        }

        OrderSide side = leg.Quantity > 0m ? OrderSide.Buy : OrderSide.Sell;
        string[] tags = [book.Reason];
        Order order = Config.Execution == ExecutionStyle.Market
            ? OrderFactory.Market(leg.Contract, side, quantity, TimeInForce.Ioc, reduceOnly: reduces, tags: tags)
            : OrderFactory.MarketToLimit(leg.Contract, side, quantity, TimeInForce.AtTheOpen, reduceOnly: reduces, tags: tags);
        SubmitOrder(order);
    }

    /// <summary>Balance, which already holds funding and costs, plus what the open legs are worth.</summary>
    private decimal Equity(CryptoPerpetual perpetual)
    {
        Currency currency = perpetual.SettlementCurrency;
        decimal balance = Portfolio.Account(perpetual.Venue)?.BalanceTotal(currency)?.Amount ?? 0m;
        return balance + (Portfolio.UnrealizedPnls(perpetual.Venue).TryGetValue(currency, out Money open) ? open.Amount : 0m);
    }

    /// <summary>What the strategy knows about one underlying: its contracts, their latest bars and the funding paid.</summary>
    private sealed class Market
    {
        private readonly Dictionary<MarketKey, Bar> _last = [];
        private readonly Dictionary<MarketKey, Queue<decimal>> _volumes = [];

        public Market(CryptoPerpetual perpetual, int fundingLookbackDays)
        {
            Perpetual = perpetual;
            Book = new SwapBook(perpetual.Id);
            Funding = new FundingHistory(fundingLookbackDays);
        }

        public CryptoPerpetual Perpetual { get; }

        public Dictionary<MarketKey, CryptoFuture> Dated { get; } = [];

        public SwapBook Book { get; }

        public FundingHistory Funding { get; }

        public UnixNanos BlockedUntil { get; set; } = UnixNanos.Zero;

        public int UnmatchedHours { get; set; }

        public void Observe(Bar bar)
        {
            MarketKey key = bar.CandleSeries.MarketKey;
            _last[key] = bar;
            Queue<decimal> volumes = _volumes.TryGetValue(key, out Queue<decimal>? seen) ? seen : _volumes[key] = new Queue<decimal>();
            volumes.Enqueue(bar.Volume.Value);
            if (volumes.Count > HoursPerDay)
            {
                volumes.Dequeue();
            }
        }

        public decimal Mark(MarketKey key) => _last[key].Close.Value;

        public bool IsCurrent(MarketKey key, UnixNanos now) =>
            _last.TryGetValue(key, out Bar bar) && bar.EventTime == now && bar.Volume.Value > 0m;

        /// <summary>Average hourly volume over the last day; zero until a contract has traded for a full day.</summary>
        public decimal AverageVolume(MarketKey key) =>
            _volumes.TryGetValue(key, out Queue<decimal>? volumes) && volumes.Count == HoursPerDay ? volumes.Average() : 0m;

        public decimal DaysToExpiry(MarketKey key, UnixNanos now) =>
            (decimal)(Dated[key].Expiration.Value - now.Value) / UnixNanos.NanosPerDay;

        /// <summary>The dated futures that traded in the hour that just closed. A stale price is not a quote.</summary>
        public IReadOnlyList<DatedQuote> Quotes(UnixNanos now) =>
            [.. Dated.Keys.Where(key => IsCurrent(key, now)).Select(key => new DatedQuote(key, Mark(key), DaysToExpiry(key, now)))];
    }
}

/// <summary>Funding that has settled, and the annual rate it amounts to over the look-back.</summary>
public sealed class FundingHistory
{
    private const decimal DaysPerYear = 365m;

    private readonly Queue<(UnixNanos Time, decimal Rate)> _rates = new();
    private readonly int _days;
    private UnixNanos? _first;

    public FundingHistory(int days) => _days = days;

    public void Add(UnixNanos time, decimal rate)
    {
        _first ??= time;
        _rates.Enqueue((time, rate));
    }

    /// <summary>Null until the history covers the look-back.</summary>
    public decimal? AnnualRate(UnixNanos now)
    {
        UnixNanos from = now - TimeSpan.FromDays(_days);
        if (_first is not { } first || first > from)
        {
            return null;
        }

        while (_rates.TryPeek(out (UnixNanos Time, decimal Rate) oldest) && oldest.Time <= from)
        {
            _rates.Dequeue();
        }

        return _rates.Sum(r => r.Rate) * DaysPerYear / _days;
    }
}
