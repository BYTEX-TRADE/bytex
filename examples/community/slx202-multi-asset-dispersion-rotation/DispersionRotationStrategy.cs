// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Slx202.DispersionRotation;

public sealed class DispersionRotationStrategy : Strategy<DispersionConfig>
{
    private readonly CandleSeries[] _series;
    private readonly CurrencyPair[] _assets = new CurrencyPair[3];
    private readonly decimal[] _close = new decimal[3];
    private readonly decimal[] _high = new decimal[3];
    private readonly DispersionModel _model;
    private long _hour = -1;
    private int _received;
    private bool _liquidating;
    private decimal? _startingCash;
    private decimal _salesLessPurchases;
    private decimal _fees;

    public DispersionRotationStrategy(DispersionConfig config) : base(config)
    {
        config.Validate();
        _model = new DispersionModel(config);
        _series = config.Markets.Select(key =>
            new CandleSeries(key, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last))).ToArray();
    }

    protected override void OnStart()
    {
        for (int i = 0; i < _series.Length; i++)
        {
            var key = _series[i].MarketKey;
            if (Cache.Instrument(key) is not CurrencyPair pair || pair.QuoteCurrency != Currencies.USDT ||
                pair.Multiplier.Value != 1m || pair.TakerFee < 0m)
            {
                throw new InvalidOperationException($"Expected a linear USDT spot pair for {key}.");
            }

            _assets[i] = pair;
        }

        if (_assets.Select(a => a.BaseCurrency).Distinct().Count() != _assets.Length)
        {
            throw new InvalidOperationException("The three base currencies must be distinct.");
        }

        foreach (var series in _series)
        {
            SubscribeBars(series);
        }
    }

    protected override void OnBar(Bar bar)
    {
        int i = Array.IndexOf(_series, bar.CandleSeries);
        long time = bar.EventTime.Value;
        if (i < 0 || bar.IsRevision || time < _hour || time % UnixNanos.NanosPerHour != 0 ||
            bar.Close.Value <= 0m || bar.High.Value < bar.Close.Value)
        {
            return;
        }

        if (time != _hour)
        {
            if (_hour >= 0 && (_received != _assets.Length || time - _hour != UnixNanos.NanosPerHour))
            {
                // No stale prices. Liquidate on the next complete observation and warm up again.
                _model.Clear();
                _liquidating = true;
            }

            _hour = time;
            _received = 0;
            Array.Clear(_close);
        }

        if (_close[i] != 0m)
        {
            return;
        }

        _close[i] = bar.Close.Value;
        _high[i] = bar.High.Value;
        if (++_received != _assets.Length)
        {
            return;
        }

        _model.Append(_close);
        if (time >= Config.FlattenFrom.Value)
        {
            _liquidating = true;
        }

        bool scheduled = time % UnixNanos.NanosPerDay == 0 && _model.Ready;
        if ((!scheduled && !_liquidating) || Cache.OrdersOpenCount(strategyId: StrategyId) != 0 ||
            Cache.OrdersInflight(strategyId: StrategyId).Count != 0)
        {
            return;
        }

        Rebalance();
    }

    private void Rebalance()
    {
        Account account = Cache.AccountForVenue(_assets[0].Venue)
            ?? throw new InvalidOperationException("A dedicated USDT account is required.");
        decimal cash = account.BalanceTotal(Currencies.USDT)?.Amount ?? 0m;
        _startingCash ??= cash;

        // In this isolated replay all fees settle in quote currency. Check the
        // actual fills against the ledger before risking cash again.
        decimal expected = _startingCash.Value + _salesLessPurchases - _fees;
        if (account.Type != AccountType.Cash || Math.Abs(cash - expected) > 0.01m)
        {
            throw new InvalidOperationException("Expected an isolated spot ledger with USDT settlement.");
        }

        decimal[] units = _assets.Select(a => Cache.PositionsOpen(marketKey: a.Id, strategyId: StrategyId)
            .Sum(p => p.SignedQuantity)).ToArray();
        if (units.Any(q => q < 0m))
        {
            throw new InvalidOperationException("A spot rotation cannot carry short inventory.");
        }

        if (_liquidating && units.All(q => q == 0m))
        {
            _liquidating = false;
            return;
        }

        decimal nav = cash + units.Select((q, i) => q * _close[i]).Sum();
        if (nav <= 0m)
        {
            throw new InvalidOperationException("Non-positive portfolio value.");
        }

        decimal[] current = units.Select((q, i) => q * _close[i] / nav).ToArray();
        decimal[] desired = _liquidating ? new decimal[_assets.Length] : _model.Targets();
        if (desired.All(w => w == 0m) && units.Any(q => q > 0m))
        {
            // An IOC sale may leave a residual. Retry a cash exit on each fresh panel.
            _liquidating = true;
        }

        decimal[] weights = desired.Select((w, i) =>
            w > 0m && Math.Abs(w - current[i]) < Config.WeightBand ? current[i] : w).ToArray();
        if (weights.Sum() > Config.GrossLimit || weights.Max() > Config.NameLimit)
        {
            weights = desired;
        }

        // Reserve cash before submitting any sell. An unconfirmed sale cannot fund a buy.
        decimal budget = account.BalanceFree(Currencies.USDT)?.Amount ?? 0m;
        decimal[] delta = new decimal[_assets.Length];
        for (int i = 0; i < _assets.Length; i++)
        {
            if (weights[i] != current[i])
            {
                decimal target = _assets[i].MakeQuantity(nav * weights[i] / _close[i]).Value;
                delta[i] = target - units[i];
            }
        }

        for (int i = 0; i < delta.Length; i++)
        {
            if (delta[i] < 0m)
            {
                Trade(i, OrderSide.Sell, -delta[i]);
            }
        }

        for (int i = 0; i < delta.Length; i++)
        {
            if (delta[i] > 0m && budget > 0m)
            {
                decimal reserve = _high[i] * (1m + _assets[i].TakerFee);
                decimal sent = Trade(i, OrderSide.Buy, Math.Min(delta[i], budget / reserve));
                budget -= sent * reserve;
            }
        }
    }

    private decimal Trade(int i, OrderSide side, decimal amount)
    {
        CurrencyPair asset = _assets[i];
        Quantity size = asset.MakeQuantity(amount);
        if (size.IsZero || size.Value < (asset.MinQuantity?.Value ?? 0m) ||
            size.Value * _close[i] < (asset.MinNotional?.Amount ?? 0m))
        {
            return 0m;
        }

        var order = OrderFactory.Market(asset.Id, side, size, TimeInForce.Ioc, reduceOnly: side == OrderSide.Sell);
        order.SetSizingReferencePrice(_close[i]);
        SubmitOrder(order);
        return size.Value;
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.Commission.Currency != Currencies.USDT)
        {
            throw new InvalidOperationException("The replay assumes quote-currency commissions.");
        }

        _salesLessPurchases += (e.IsBuy ? -1m : 1m) * e.LastQty.Value * e.LastPx.Value;
        _fees += e.Commission.Amount;
    }

    protected override void OnOrderRejected(OrderRejected e) =>
        Log.LogWarning("Rejected {Order} on {Market}: {Reason}", e.ClientOrderId, e.MarketKey, e.Reason);

    protected override void OnOrderDenied(OrderDenied e) =>
        Log.LogWarning("Denied {Order} on {Market}: {Reason}", e.ClientOrderId, e.MarketKey, e.Reason);

    protected override void OnStop()
    {
        foreach (var series in _series)
        {
            UnsubscribeBars(series);
        }

        Log.LogInformation("Sales less purchases {Trading} USDT, commissions {Fees} USDT", _salesLessPurchases, _fees);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _model.Clear();
        Array.Clear(_close);
        Array.Clear(_high);
        _hour = -1;
        _received = 0;
        _liquidating = false;
        _startingCash = null;
        _salesLessPurchases = _fees = 0m;
    }
}
