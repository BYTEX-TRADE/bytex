using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Slx202.VolMomentum;

internal sealed class VolMomentumStrategy(Settings settings) : Strategy<Settings>(settings)
{
    private readonly SynchronizedBars _bars = new(settings.Series);
    private readonly CurrencyPair[] _legs = new CurrencyPair[4];
    private RiskBudget _risk = new(settings);
    private decimal _peak;
    private decimal _equity;
    private bool _draining;

    protected override void OnStart()
    {
        for (int i = 0; i < _legs.Length; i++)
        {
            CandleSeries series = Config.Series[i];
            _legs[i] = Cache.Instrument(series.MarketKey) as CurrencyPair
                ?? throw new InvalidOperationException($"Missing spot market for {series}.");
            SubscribeBars(series);
        }
    }

    private decimal Inventory(int index) =>
        Cache.PositionsOpen(marketKey: _legs[index].Id, strategyId: StrategyId).Sum(p => p.SignedQuantity);

    private bool Settled() => Cache.OrdersInflight(strategyId: StrategyId).Count == 0 &&
        Cache.OrdersOpenCount(strategyId: StrategyId) == 0;

    protected override void OnBar(Bar bar)
    {
        if (!_bars.Accept(bar))
        {
            return;
        }

        long time = bar.EventTime.Value;
        if (_bars.Gap)
        {
            _risk = new RiskBudget(Config);
            _draining = true;
        }

        // The UTC rebalance uses the preceding 20:00 panel, including its post-fee equity and peak.
        if (_draining || time >= Config.FlattenAt)
        {
            if (Settled())
            {
                foreach (CurrencyPair leg in _legs)
                {
                    CloseAllPositions(leg.Id);
                }

                _draining = Cache.PositionsOpen(strategyId: StrategyId).Count > 0;
            }
        }
        else if (time % UnixNanos.NanosPerDay == 0 && _risk.Ready && _equity > 0 && Settled())
        {
            Rebalance();
        }

        _risk.Observe(_bars.Closes);
        CurrencyPair first = _legs[0];
        _equity = Portfolio.Account(first.Id.Venue)?.BalanceTotal(first.QuoteCurrency)?.Amount
            ?? throw new InvalidOperationException("A dedicated USDT cash account is required.");
        for (int i = 0; i < _legs.Length; i++)
        {
            _equity += Inventory(i) * _bars.Closes[i];
        }

        _peak = Math.Max(_peak, _equity);
    }

    private void Rebalance()
    {
        decimal[] weights = _risk.Targets(1m - _equity / _peak, out decimal brake);
        decimal[] changes = new decimal[_legs.Length];
        for (int i = 0; i < _legs.Length; i++)
        {
            decimal held = Inventory(i);
            decimal raw = _risk.BufferedUnits(i, held, _equity, weights[i], brake);
            decimal target = _legs[i].MakeQuantity(raw).Value;
            if (target * _risk.Last[i] < 25m)
            {
                target = 0m;
            }

            decimal delta = target - held;
            if (target == 0m || Math.Abs(delta) * _risk.Last[i] >= 25m)
            {
                changes[i] = delta;
            }
        }

        // The full vector is fixed before the first order. Never assume an unsettled sale funded a buy.
        for (int i = 0; i < _legs.Length; i++)
        {
            if (changes[i] < 0m)
            {
                CurrencyPair leg = _legs[i];
                SubmitOrder(OrderFactory.Market(leg.Id, OrderSide.Sell, leg.MakeQuantity(-changes[i]),
                    TimeInForce.Ioc, reduceOnly: true));
            }
        }

        if (!Settled())
        {
            return;
        }

        CurrencyPair first = _legs[0];
        decimal cash = Portfolio.Account(first.Id.Venue)?.BalanceFree(first.QuoteCurrency)?.Amount ?? 0m;
        decimal available = Math.Max(0m, cash - 0.05m * _equity);
        for (int i = 0; i < _legs.Length; i++)
        {
            if (changes[i] <= 0m)
            {
                continue;
            }

            CurrencyPair leg = _legs[i];
            decimal price = _bars.Closes[i] + leg.PriceIncrement.Value;
            decimal unitCost = price * (1m + leg.TakerFee);
            Quantity qty = leg.MakeQuantity(Math.Min(changes[i], available / unitCost));
            if (qty.Value * price >= 10m)
            {
                available -= qty.Value * unitCost;
                SubmitOrder(OrderFactory.Market(leg.Id, OrderSide.Buy, qty, TimeInForce.Ioc));
            }
        }
    }
}
