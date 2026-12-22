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

namespace ListingFade;

public sealed record ListingFadeConfig : StrategyConfig
{
    /// <summary>The contract held long against the shorts. Every other instrument of its venue is a candidate.</summary>
    public required MarketKey HedgeMarketKey { get; init; }

    /// <summary>Complete UTC days to let pass after the listing before selling.</summary>
    public int WaitDays { get; init; } = 3;

    public int HoldDays { get; init; } = 30;

    /// <summary>Distance of the resting stop above the entry fill, as a fraction of it.</summary>
    public decimal StopFraction { get; init; } = 0.5m;

    /// <summary>Share of equity lost when one stop fills at its trigger, before fees and the hedge.</summary>
    public decimal RiskPerName { get; init; } = 0.01m;

    public int MaxNames { get; init; } = 10;

    /// <summary>Shorts plus hedge, as a multiple of equity.</summary>
    public decimal MaxGrossExposure { get; init; } = 0.5m;

    /// <summary>No new shorts for the rest of a UTC month in which equity has fallen by this fraction.</summary>
    public decimal MonthlyLossLimit { get; init; } = 0.03m;

    /// <summary>A short whose contract has printed no candle for this long is closed.</summary>
    public int MaxDataGapHours { get; init; } = 24;

    /// <summary>Hedge notional per unit of short notional at entry. Zero trades the short alone.</summary>
    public decimal HedgeRatio { get; init; } = 1m;
}

/// <summary>The decisions, free of engine state so that each can be tested alone.</summary>
public static class ListingFadeRules
{
    public static readonly TimeSpan BarLength = TimeSpan.FromHours(1);

    /// <summary>
    /// The first midnight UTC that has <paramref name="waitDays"/> complete days between itself and the listing.
    /// The listing hour is the open of the first candle, one bar before its close.
    /// </summary>
    public static UnixNanos EntryDue(UnixNanos firstBarClose, int waitDays) =>
        (firstBarClose - BarLength).CeilTo(UnixNanos.NanosPerDay) + TimeSpan.FromDays(waitDays);

    /// <summary>Notional at which a fill at the stop costs <paramref name="riskPerName"/> of equity.</summary>
    public static decimal ShortNotional(decimal equity, decimal riskPerName, decimal stopFraction) =>
        equity * riskPerName / stopFraction;

    public static decimal StopPrice(decimal entryPrice, decimal stopFraction) => entryPrice * (1m + stopFraction);

    /// <summary>Why a new short may not be opened, or null when it may.</summary>
    public static string? EntryBlock(ListingFadeConfig config, int openNames, decimal grossExposure, decimal shortNotional, decimal equity, decimal monthOpenEquity)
    {
        if (openNames >= config.MaxNames)
        {
            return "every slot is taken";
        }

        if (equity <= monthOpenEquity * (1m - config.MonthlyLossLimit))
        {
            return "the monthly loss limit is reached";
        }

        return grossExposure + (shortNotional * (1m + config.HedgeRatio)) > equity * config.MaxGrossExposure
            ? "gross exposure would pass its cap"
            : null;
    }
}

/// <summary>
/// Sells each newly listed perpetual a few days after its first candle and holds one netted long hedge of equal
/// notional against all of them. A short ends after a fixed time, at its resting stop, or when its candles stop.
/// </summary>
public sealed class ListingFadeStrategy : Strategy<ListingFadeConfig>
{
    private readonly Dictionary<MarketKey, Listing> _listings = new();
    private Instrument? _hedge;
    private decimal _hedgePrice;
    private UnixNanos? _firstHedgeBar;
    private (int Year, int Month) _month;
    private decimal _monthOpenEquity;

    public ListingFadeStrategy(ListingFadeConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(config.WaitDays);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.HoldDays);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.StopFraction);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.RiskPerName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.MaxNames);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.MaxDataGapHours);
        ArgumentOutOfRangeException.ThrowIfNegative(config.HedgeRatio);
    }

    /// <summary>What the strategy knows about one contract. It is offered one short in its life.</summary>
    private sealed class Listing(Instrument instrument)
    {
        public Instrument Instrument { get; } = instrument;

        public UnixNanos? FirstBar { get; set; }

        public UnixNanos LastBar { get; set; }

        public decimal LastPrice { get; set; }

        public bool Decided { get; set; }

        public Order? Entry { get; set; }

        public Order? Stop { get; set; }

        public Order? Exit { get; set; }

        public UnixNanos ExitDue { get; set; }

        /// <summary>Contracts sold and not yet bought back.</summary>
        public decimal Quantity { get; set; }

        /// <summary>Hedge contracts this short asks for.</summary>
        public decimal HedgeQuantity { get; set; }

        public bool HoldsSlot => Quantity > 0m || Entry is { IsClosed: false };
    }

    protected override void OnStart()
    {
        _hedge = Cache.Instrument(Config.HedgeMarketKey);
        if (_hedge is null)
        {
            Log.LogError("Hedge instrument {MarketKey} not found. Nothing will be traded.", Config.HedgeMarketKey);
            return;
        }

        SubscribeBars(Series(_hedge.Id));
        foreach (Instrument instrument in Cache.Instruments(_hedge.Venue).Where(i => i.Id != _hedge.Id).OrderBy(i => i.Id.Value, StringComparer.Ordinal))
        {
            _listings.Add(instrument.Id, new Listing(instrument));
            SubscribeBars(Series(instrument.Id));
        }
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.CandleSeries.MarketKey == Config.HedgeMarketKey)
        {
            OnHedgeBar(bar);
        }
        else if (_listings.TryGetValue(bar.CandleSeries.MarketKey, out Listing? listing))
        {
            OnListingBar(listing, bar);
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (!_listings.TryGetValue(e.MarketKey, out Listing? listing))
        {
            return;
        }

        decimal quantity = e.LastQty.Value;
        if (e.IsSell)
        {
            listing.Quantity += quantity;
            listing.HedgeQuantity += Config.HedgeRatio * quantity * e.LastPx.Value / _hedgePrice;
            if (listing.Stop is null)
            {
                listing.ExitDue = e.EventTime + TimeSpan.FromDays(Config.HoldDays);
                PlaceStop(listing, e.LastPx.Value);
            }
        }
        else
        {
            decimal left = Math.Max(0m, listing.Quantity - quantity);
            listing.HedgeQuantity = left == 0m ? 0m : listing.HedgeQuantity * left / listing.Quantity;
            listing.Quantity = left;
            if (left == 0m && listing.Stop is { IsClosed: false } stop && stop.ClientOrderId != e.ClientOrderId)
            {
                CancelOrder(stop);
            }
        }

        SyncHedge();
    }

    protected override void OnOrderDenied(OrderDenied e) => OnRefused(e.MarketKey, e.ClientOrderId, e.Reason);

    protected override void OnOrderRejected(OrderRejected e) => OnRefused(e.MarketKey, e.ClientOrderId, e.Reason);

    protected override void OnStop()
    {
        CancelAllOrdersAllInstruments();
        CloseAllPositionsAllInstruments();
    }

    protected override void OnReset()
    {
        _listings.Clear();
        _hedge = null;
        _hedgePrice = 0m;
        _firstHedgeBar = null;
        _month = default;
        _monthOpenEquity = 0m;
    }

    private static CandleSeries Series(MarketKey marketKey) => new(marketKey, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    private void OnHedgeBar(Bar bar)
    {
        _hedgePrice = bar.Close.Value;
        _firstHedgeBar ??= bar.EventTime;

        // The candle that closes at midnight still belongs to the month it traded in.
        DateTimeOffset traded = (bar.EventTime - ListingFadeRules.BarLength).ToDateTimeOffset();
        if (_month != (traded.Year, traded.Month))
        {
            _month = (traded.Year, traded.Month);
            _monthOpenEquity = Equity();
        }

        foreach (Listing listing in _listings.Values)
        {
            if (listing.Quantity > 0m && bar.EventTime - listing.LastBar >= TimeSpan.FromHours(Config.MaxDataGapHours))
            {
                Close(listing, "exit:no-data");
            }
        }

        SyncHedge();
    }

    private void OnListingBar(Listing listing, Bar bar)
    {
        listing.LastBar = bar.EventTime;
        listing.LastPrice = bar.Close.Value;
        listing.FirstBar ??= bar.EventTime;

        if (listing.Quantity > 0m)
        {
            if (bar.EventTime >= listing.ExitDue)
            {
                Close(listing, "exit:time");
            }

            return;
        }

        UnixNanos due = ListingFadeRules.EntryDue(listing.FirstBar.Value, Config.WaitDays);
        if (listing.Decided || bar.EventTime < due)
        {
            return;
        }

        listing.Decided = true;

        // A contract that was already printing when the hedge feed began is old, not new.
        bool isNew = _firstHedgeBar is { } start && listing.FirstBar.Value - start >= TimeSpan.FromDays(1);
        if (isNew && bar.EventTime - due < TimeSpan.FromDays(1))
        {
            TryEnter(listing);
        }
    }

    private void TryEnter(Listing listing)
    {
        decimal equity = Equity();
        decimal notional = ListingFadeRules.ShortNotional(equity, Config.RiskPerName, Config.StopFraction);
        int names = _listings.Values.Count(l => l.HoldsSlot);
        if (ListingFadeRules.EntryBlock(Config, names, GrossExposure(), notional, equity, _monthOpenEquity) is { } reason)
        {
            Log.LogInformation("{MarketKey} skipped: {Reason}", listing.Instrument.Id, reason);
            return;
        }

        Quantity quantity = listing.Instrument.MakeQuantity(notional / listing.LastPrice);
        if (quantity.IsZero)
        {
            return;
        }

        listing.Entry = OrderFactory.Market(listing.Instrument.Id, OrderSide.Sell, quantity);
        SubmitOrder(listing.Entry);
    }

    private void PlaceStop(Listing listing, decimal entryPrice)
    {
        Price trigger = listing.Instrument.MakePrice(ListingFadeRules.StopPrice(entryPrice, Config.StopFraction));
        listing.Stop = OrderFactory.StopMarket(listing.Instrument.Id, OrderSide.Buy, listing.Entry!.Quantity, trigger, reduceOnly: true, tags: ["exit:stop"]);
        SubmitOrder(listing.Stop);
    }

    private void Close(Listing listing, string tag)
    {
        if (listing.Exit is { IsClosed: false })
        {
            return;
        }

        if (listing.Entry is { IsClosed: false } entry)
        {
            CancelOrder(entry);
        }

        // The stop stays until the position is flat, so a partly filled exit is still protected.
        listing.Exit = OrderFactory.Market(listing.Instrument.Id, OrderSide.Buy, listing.Instrument.MakeQuantity(listing.Quantity), reduceOnly: true, tags: [tag]);
        SubmitOrder(listing.Exit);
    }

    private void OnRefused(MarketKey marketKey, ClientOrderId orderId, string reason)
    {
        Log.LogWarning("Order {OrderId} on {MarketKey} refused: {Reason}", orderId, marketKey, reason);
        if (_listings.TryGetValue(marketKey, out Listing? listing) && listing.Quantity > 0m && listing.Stop?.ClientOrderId == orderId)
        {
            Close(listing, "exit:no-stop");
        }
    }

    /// <summary>
    /// Trades the difference between the hedge held and the hedge the open shorts ask for. It rounds the total, not
    /// each short, and is safe to repeat: an order that was refused or only partly filled is made good on the next bar.
    /// </summary>
    private void SyncHedge()
    {
        if (_hedge is null || Cache.OrdersOpen(marketKey: _hedge.Id).Count > 0 || Cache.OrdersInflight(marketKey: _hedge.Id).Count > 0)
        {
            return;
        }

        decimal step = _hedge.SizeIncrement.Value;
        decimal target = decimal.Round(_listings.Values.Sum(l => l.HedgeQuantity) / step, MidpointRounding.AwayFromZero) * step;
        decimal change = target - Portfolio.NetPosition(_hedge.Id);
        if (change != 0m)
        {
            SubmitOrder(OrderFactory.Market(_hedge.Id, change > 0m ? OrderSide.Buy : OrderSide.Sell, _hedge.MakeQuantity(Math.Abs(change)), reduceOnly: change < 0m, tags: ["hedge"]));
        }
    }

    private decimal GrossExposure() =>
        _listings.Values.Sum(l => l.Quantity * l.LastPrice) + (Math.Abs(Portfolio.NetPosition(Config.HedgeMarketKey)) * _hedgePrice);

    private decimal Equity()
    {
        Currency currency = _hedge!.SettlementCurrency;
        decimal balance = Portfolio.Account(_hedge.Venue)?.BalanceTotal(currency)?.Amount ?? 0m;
        return balance + (Portfolio.UnrealizedPnls(_hedge.Venue).TryGetValue(currency, out Money open) ? open.Amount : 0m);
    }
}
