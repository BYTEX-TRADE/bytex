using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Slx202.MultiVenueEthMaker;

/// <summary>
/// Quotes are local to one cash account. The peer supplies a signal, never cash or sellable ETH.
/// </summary>
internal sealed class EthMakerStrategy : Strategy<MakerSettings>
{
    private readonly VenueSpread _spread;
    private CurrencyPair? _binance;
    private CurrencyPair? _okx;
    private Bar? _binanceBar;
    private Bar? _okxBar;
    private long _lastBinance;
    private long _lastOkx;

    public EthMakerStrategy(MakerSettings settings)
        : base(settings)
    {
        _spread = new VenueSpread(settings.Lookback);
    }

    protected override void OnStart()
    {
        _binance = Resolve(Config.Binance.MarketKey);
        _okx = Resolve(Config.Okx.MarketKey);
        SubscribeBars(Config.Binance);
        SubscribeBars(Config.Okx);
    }

    private CurrencyPair Resolve(MarketKey key)
    {
        if (Cache.Instrument(key) is not CurrencyPair spot || spot.BaseCurrency.Code != "ETH" ||
            spot.QuoteCurrency.Code != "USDT" || spot.Multiplier.Value != 1m)
        {
            throw new InvalidOperationException($"Missing ETH/USDT spot metadata for {key}.");
        }

        if (PositionFor(key) is not null || HasOrder(key))
        {
            throw new InvalidOperationException($"Start this replay flat with no strategy orders on {key}.");
        }

        return spot;
    }

    private Position? PositionFor(MarketKey key) =>
        Cache.PositionsOpen(marketKey: key, strategyId: StrategyId).SingleOrDefault();

    private bool HasOrder(MarketKey key) =>
        Cache.OrdersOpen(marketKey: key, strategyId: StrategyId).Count != 0 ||
        Cache.OrdersInflight(marketKey: key, strategyId: StrategyId).Count != 0;

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision || bar.Close.Value <= 0m || bar.High.Value < bar.Low.Value ||
            _binance is null || _okx is null)
        {
            return;
        }

        long time = bar.EventTime.Value;
        if (bar.CandleSeries == Config.Binance && time > _lastBinance)
        {
            _lastBinance = time;
            _binanceBar = bar;
        }
        else if (bar.CandleSeries == Config.Okx && time > _lastOkx)
        {
            _lastOkx = time;
            _okxBar = bar;
        }
        else
        {
            return;
        }

        // Only this venue has necessarily traversed its next bar. Its peer may still be matching.
        Retire(bar.CandleSeries.MarketKey);
        if (_binanceBar is not { } binance || _okxBar is not { } okx || binance.EventTime != okx.EventTime)
        {
            return;
        }

        _binanceBar = _okxBar = null;
        RelativeValue? value = _spread.Observe(binance, okx);
        if (value is not { } paired || time >= Config.ReduceOnlyFrom.Value)
        {
            OfferResidual(_binance, binance.Close.Value);
            OfferResidual(_okx, okx.Close.Value);
            return;
        }

        // A negative local score denotes a discount on either venue.
        Quote(_binance, binance, paired.GapBps, paired.Score, paired.ChangeBps, paired.OkxMove, paired.BinanceWidth);
        Quote(_okx, okx, -paired.GapBps, -paired.Score, -paired.ChangeBps, paired.BinanceMove, paired.OkxWidth);
    }

    private void Quote(CurrencyPair pair, Bar bar, decimal gap, decimal score, decimal change,
        decimal peerMove, decimal width)
    {
        if (HasOrder(pair.Id))
        {
            return;
        }

        decimal close = bar.Close.Value;
        Position? position = PositionFor(pair.Id);
        decimal inventory = (position?.Quantity.Value ?? 0m) * close;
        decimal usage = Math.Min(1m, inventory / Config.InventoryLimit);
        if (position is not null)
        {
            long age = (bar.EventTime.Value - position.TsOpened.Value) / (4 * UnixNanos.NanosPerHour);
            if (age >= Config.MaxAgeBars || close <= position.AvgPxOpen * 0.97m || usage >= 1m)
            {
                Offer(pair, position, close, close);
                return;
            }

            if (score >= -0.5m)
            {
                // Ask nearer to the market as inventory grows. Give up the cost floor at the age limit.
                decimal markup = Math.Max(0.001m, width * 0.20m * (1m - usage));
                decimal floor = position.AvgPxOpen * (1m + 2m * pair.MakerFee + 0.001m);
                Offer(pair, position, close, Math.Max(floor, close * (1m + markup)));
                return;
            }
        }

        bool lagging = gap <= -Config.MinGapBps && score <= -Config.EntryScore && change < 0m && peerMove > 0m;
        if (lagging)
        {
            Bid(pair, close, width, inventory, usage);
        }
    }

    private void Bid(CurrencyPair pair, decimal close, decimal width, decimal inventory, decimal usage)
    {
        decimal tick = pair.PriceIncrement.Value;
        decimal discount = Math.Max(0.002m, 0.30m * width) * (1m + usage);
        decimal bid = decimal.Floor(close * (1m - discount) / tick) * tick;
        if (bid <= 0m || bid >= close)
        {
            return;
        }

        decimal cash = Cache.AccountForVenue(pair.Venue)?.BalanceFree(pair.QuoteCurrency)?.Amount ?? 0m;
        decimal capacity = Math.Min(Config.InventoryLimit - inventory, Config.QuoteNotional * (1m - usage));
        decimal size = Math.Min(capacity / close, cash / (bid * (1m + Math.Max(pair.TakerFee, pair.MakerFee))));
        size = Math.Min(size, (pair.MaxNotional?.Amount ?? Config.InventoryLimit) / bid);
        size = Math.Min(size, pair.MaxQuantity?.Value ?? decimal.MaxValue);
        if (size <= 0m)
        {
            return;
        }

        PostQuote(pair, OrderSide.Buy, pair.MakeQuantity(size), pair.MakePrice(bid));
    }

    private void OfferResidual(CurrencyPair pair, decimal close)
    {
        if (!HasOrder(pair.Id) && PositionFor(pair.Id) is { IsLong: true } position)
        {
            Offer(pair, position, close, close);
        }
    }

    private void Offer(CurrencyPair pair, Position position, decimal close, decimal target)
    {
        decimal tick = pair.PriceIncrement.Value;
        decimal ask = Math.Max(close + tick, decimal.Ceiling(target / tick) * tick);
        decimal free = Cache.AccountForVenue(pair.Venue)?.BalanceFree(pair.BaseCurrency)?.Amount ?? 0m;
        Quantity quantity = pair.MakeQuantity(Math.Min(position.Quantity.Value, free));
        PostQuote(pair, OrderSide.Sell, quantity, pair.MakePrice(ask));
    }

    private void PostQuote(CurrencyPair pair, OrderSide side, Quantity quantity, Price limit)
    {
        if (quantity.IsZero || quantity.Value < (pair.MinQuantity?.Value ?? 0m) ||
            quantity.Value * limit.Value < (pair.MinNotional?.Amount ?? 0m))
        {
            return;
        }

        LimitOrder order = OrderFactory.Limit(pair.Id, side, quantity, limit,
            postOnly: true, reduceOnly: side == OrderSide.Sell,
            tags: side == OrderSide.Buy ? ["lag:bid"] : ["exit:passive"]);
        order.SetSizingReferencePrice(limit.Value);
        SubmitOrder(order);
    }

    private void Retire(MarketKey key)
    {
        foreach (Order order in Cache.OrdersOpen(marketKey: key, strategyId: StrategyId))
        {
            if (!order.IsPending)
            {
                CancelOrder(order);
            }
        }
    }

    protected override void OnStop()
    {
        Retire(Config.Binance.MarketKey);
        Retire(Config.Okx.MarketKey);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _spread.Clear();
        _binance = _okx = null;
        _lastBinance = _lastOkx = 0;
        _binanceBar = _okxBar = null;
    }
}
