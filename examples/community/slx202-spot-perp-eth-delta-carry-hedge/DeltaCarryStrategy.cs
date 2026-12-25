using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Slx202.DeltaCarry;

internal sealed class DeltaCarryStrategy(Settings settings) : Strategy<Settings>(settings)
{
    private enum Phase { Flat, Entering, Hedged, Exiting }

    private readonly SynchronizedBars _bars = new(settings.Series);
    private BasisWindow _history = new();
    private CurrencyPair _spot = null!;
    private CryptoPerpetual _perp = null!;
    private Phase _phase;
    private long _firstFill;
    private long _lastPair;
    private decimal _hurdle;

    protected override void OnStart()
    {
        _spot = Cache.Instrument(Config.Series[0].MarketKey) as CurrencyPair
            ?? throw new InvalidOperationException("Missing spot ETH.");
        _perp = Cache.Instrument(Config.Series[1].MarketKey) as CryptoPerpetual
            ?? throw new InvalidOperationException("Missing ETH swap.");
        if (_perp.IsInverse || _perp.Multiplier.Value != 1m || _perp.Id.Venue == _spot.Id.Venue ||
            _perp.SizeIncrement.Value % _spot.SizeIncrement.Value != 0 ||
            _perp.BaseCurrency != _spot.BaseCurrency || _perp.QuoteCurrency != _spot.QuoteCurrency)
        {
            throw new InvalidOperationException("Expected separate books and compatible linear ETH lots.");
        }

        // Both sides on both venues. The hurdle and posted fees use the same frozen instrument rates.
        _hurdle = 20_000m * (_spot.MakerFee + _perp.MakerFee);
        SubscribeBars(Config.Series[0]);
        SubscribeBars(Config.Series[1]);
    }

    protected override void OnBar(Bar bar)
    {
        long now = bar.EventTime.Value;
        if (!bar.IsRevision && _lastPair > 0 && now - _lastPair > SynchronizedBars.Step)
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
            _history = new BasisWindow();
            _phase = Phase.Exiting;
        }

        decimal spot = _bars.Closes[0];
        decimal perp = _bars.Closes[1];
        decimal basis = 10_000m * (perp / spot - 1m);

        // Both paths have matched before we cancel any one-hour remainder or read the inventory.
        CancelOrders(Cache.OrdersOpen(strategyId: StrategyId));
        if (Settled())
        {
            Reconcile(now, basis, _history.Prior());
        }

        _history.Observe(spot, basis);
    }

    private bool Settled() => Cache.OrdersOpenCount(strategyId: StrategyId) == 0 &&
        Cache.OrdersInflight(strategyId: StrategyId).Count == 0;

    private decimal Units(Instrument leg) =>
        Cache.PositionsOpen(marketKey: leg.Id, strategyId: StrategyId).Sum(p => p.SignedQuantity);

    private void Reconcile(long now, decimal basis, Regime? prior)
    {
        decimal longEth = Units(_spot);
        decimal shortEth = -Units(_perp);
        if (_phase == Phase.Exiting || now >= Config.FlattenAt || prior is not { } risk ||
            risk.Rms >= Config.PanicRms || longEth < 0m || shortEth < 0m)
        {
            Flatten();
            return;
        }

        decimal gap = basis - risk.Fair;
        if (longEth == 0m && shortEth == 0m)
        {
            bool fresh = _phase == Phase.Flat;
            _phase = Phase.Flat;
            if (fresh && risk.Rms < Config.EntryRms && basis > 0m && gap > _hurdle &&
                gap >= Config.EntryZ * risk.Dispersion)
            {
                Enter(risk.Rms);
            }

            return;
        }

        if (_phase == Phase.Entering)
        {
            _firstFill = now;
            _phase = Phase.Hedged;
        }

        if (_phase != Phase.Hedged || now - _firstFill >= Config.MaxHours * SynchronizedBars.Step)
        {
            Flatten();
            return;
        }

        // Match ETH units, not USDT notionals. A price change alone cannot change linear delta.
        decimal delta = longEth - shortEth;
        if (Math.Abs(delta) > Config.DeltaBand * Math.Max(longEth, shortEth))
        {
            Trim(delta, longEth, shortEth);
            return;
        }

        if (gap <= 0m)
        {
            _phase = Phase.Exiting;
            Post(_spot, OrderSide.Sell, longEth, 0, true);
            Post(_perp, OrderSide.Buy, shortEth, 1, true);
        }
    }

    private void Enter(decimal rms)
    {
        decimal budget = Config.LegBudget * Config.VolBudget / Math.Max(Config.VolBudget, rms);
        decimal price = Math.Max(_bars.Closes[0], _bars.Closes[1] + Config.PerpTicks * _perp.PriceIncrement.Value);
        decimal quantity = _perp.MakeQuantity(budget / price).Value;
        if (quantity * Math.Min(_bars.Closes[0], _bars.Closes[1]) < 25m)
        {
            return;
        }

        foreach (CandleSeries series in Config.Series)
        {
            decimal free = Portfolio.Account(series.MarketKey.Venue)?.BalanceFree(_spot.QuoteCurrency)?.Amount ?? 0m;
            if (free < budget * 1.01m)
            {
                return;
            }
        }

        _phase = Phase.Entering;
        Post(_spot, OrderSide.Buy, quantity, 0, false);
        Post(_perp, OrderSide.Sell, quantity, 1, false);
    }

    private void Post(Instrument leg, OrderSide side, decimal units, int index, bool reduce)
    {
        int ticks = index == 0 ? Config.SpotTicks : Config.PerpTicks;
        decimal offset = ticks * leg.PriceIncrement.Value;
        Price price = leg.MakePrice(_bars.Closes[index] + (side == OrderSide.Buy ? -offset : offset));
        SubmitOrder(OrderFactory.Limit(leg.Id, side, leg.MakeQuantity(units), price, postOnly: true, reduceOnly: reduce));
    }

    private void Trim(decimal delta, decimal longEth, decimal shortEth)
    {
        // Reduce only the excess, never double down on the missing side. Flat if no viable common lot remains.
        Instrument heavy = delta > 0 ? _spot : _perp;
        Quantity excess = heavy.MakeQuantity(Math.Abs(delta));
        decimal lowerPrice = Math.Min(_bars.Closes[0], _bars.Closes[1]);
        if (Math.Min(longEth, shortEth) * lowerPrice < 25m || excess.Value * lowerPrice < 25m)
        {
            Flatten();
            return;
        }

        OrderSide side = delta > 0m ? OrderSide.Sell : OrderSide.Buy;
        SubmitOrder(OrderFactory.Market(heavy.Id, side, excess, reduceOnly: true));
    }

    private void Flatten()
    {
        _phase = Phase.Exiting;
        CloseAllPositions(_spot.Id);
        CloseAllPositions(_perp.Id);
        if (Settled() && Cache.PositionsOpen(strategyId: StrategyId).Count == 0)
        {
            _phase = Phase.Flat;
        }
    }

    protected override void OnStop() => CancelOrders(Cache.OrdersOpen(strategyId: StrategyId));
}
