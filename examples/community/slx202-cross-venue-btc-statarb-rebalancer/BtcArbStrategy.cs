using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Slx202.BtcArb;

internal sealed class BtcArbStrategy(Settings settings) : Strategy<Settings>(settings)
{
    private readonly SynchronizedBars _bars = new(settings.Series);
    private readonly CurrencyPair[] _legs = new CurrencyPair[2];
    private SpreadBook _book = new(settings);
    private long _lastPair;

    protected override void OnStart()
    {
        for (int i = 0; i < _legs.Length; i++)
        {
            CandleSeries series = Config.Series[i];
            _legs[i] = Cache.Instrument(series.MarketKey) as CurrencyPair
                ?? throw new InvalidOperationException($"Expected a cash instrument for {series}.");
            SubscribeBars(series);
        }
    }

    protected override void OnBar(Bar bar)
    {
        long now = bar.EventTime.Value;
        if (!bar.IsRevision && _lastPair != 0 && now - _lastPair > SynchronizedBars.Step)
        {
            CancelOrders(Cache.OrdersOpen(strategyId: StrategyId));
        }

        if (!_bars.Accept(bar))
        {
            return;
        }

        _lastPair = now;
        if (_bars.Gap)
        {
            _book = new SpreadBook(Config);
        }

        decimal[] px = _bars.Closes;
        decimal spread = 20_000m * (px[0] - px[1]) / (px[0] + px[1]);
        decimal difference = 10_000m * Math.Abs(_legs[0].MakerFee - _legs[1].MakerFee);
        int tilt = _book.Signal(spread, difference);
        bool drain = now >= Config.ReduceFrom || !_book.Ready;

        // Opposite inventory targets sum to twice the center. Unmatched fills need no transfers.
        for (int i = 0; i < _legs.Length; i++)
        {
            decimal target = drain ? 0m : Config.CenterBtc + (i == 0 ? -tilt : tilt) * Config.ClipBtc;
            Reconcile(i, now, target, drain);
        }

        _book.Observe(spread, px);
    }

    private void Reconcile(int i, long now, decimal target, bool drain)
    {
        CurrencyPair leg = _legs[i];
        if (Cache.OrdersInflight(marketKey: leg.Id, strategyId: StrategyId).Count > 0)
        {
            return;
        }

        IReadOnlyList<Order> active = Cache.OrdersOpen(marketKey: leg.Id, strategyId: StrategyId);
        decimal held = Cache.PositionsOpen(marketKey: leg.Id, strategyId: StrategyId).Sum(p => p.SignedQuantity);
        decimal delta = target - held;
        if (now >= Config.FlattenAt || active.Count > 1 || delta == 0m || (!drain && Math.Abs(delta) <= Config.ClipBtc / 4m))
        {
            CancelOrders(active);
            if (now >= Config.FlattenAt && held > 0 && active.All(o => o.IsClosed))
            {
                CloseAllPositions(leg.Id);
            }

            return;
        }

        bool buy = delta > 0m;
        decimal mark = _bars.Closes[i];
        decimal tick = leg.PriceIncrement.Value;
        decimal skew = (held - Config.CenterBtc) / (2m * Config.ClipBtc);
        decimal width = drain ? tick : mark * _book.Offset(i, leg.MakerFee, skew, buy);
        decimal level = buy ? decimal.Floor((mark - width) / tick) : decimal.Ceiling((mark + width) / tick);
        Price price = leg.MakePrice(level * tick);
        decimal room = buy ? Config.CenterBtc + 2m * Config.ClipBtc - held : held;
        decimal size = Math.Min(room, Math.Abs(delta));
        Quantity qty = leg.MakeQuantity(drain ? size : Math.Min(Config.ClipBtc, size));
        OrderSide side = buy ? OrderSide.Buy : OrderSide.Sell;

        if (active.Count == 1)
        {
            Order old = active[0];
            bool stale = now - old.CreatedTime.Value >= Config.MaxQuoteBars * SynchronizedBars.Step;
            bool drift = old.Price is not { } prior || Math.Abs(price.Value - prior.Value) >= Math.Max(2m * tick, width / 4m);
            if (old.Side == side && old.LeavesQuantity == qty && !stale && !drift)
            {
                return;
            }

            CancelOrder(old);
            // A live cancel may be asynchronous. Do not spend the same local collateral twice.
            if (!old.IsClosed)
            {
                return;
            }
        }

        var account = Portfolio.Account(leg.Id.Venue);
        decimal free = account?.BalanceFree(buy ? leg.QuoteCurrency : leg.BaseCurrency)?.Amount ?? 0m;
        decimal required = buy ? qty.Value * price.Value * (1m + leg.MakerFee) : qty.Value;
        if (free < required || qty.IsZero || qty.Value * price.Value < 10m)
        {
            return;
        }

        SubmitOrder(OrderFactory.Limit(leg.Id, side, qty, price, postOnly: true, reduceOnly: !buy));
    }

    protected override void OnStop() => CancelOrders(Cache.OrdersOpen(strategyId: StrategyId));
}
