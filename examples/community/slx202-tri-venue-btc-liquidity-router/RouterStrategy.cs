using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Slx202.TriVenue;

public sealed record RouterConfig : StrategyConfig
{
    public required decimal CorePerVenue { get; init; }

    public required decimal MaxPerVenue { get; init; }

    public required decimal CashFloor { get; init; }

    public required decimal Clip { get; init; }

    public required decimal ZThreshold { get; init; }

    public required UnixNanos WindDown { get; init; }

    public required bool EnableRouting { get; init; }
}

/// <summary>Own BTC locally before offering it. A one-sided fill suspends new pairs until repaired.</summary>
public sealed class RouterStrategy : Strategy<RouterConfig>
{
    private static readonly MarketKey[] Keys =
    [
        MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT"),
        MarketKey.Parse("bx-market:v2/OKX/BTC-USDT"),
        MarketKey.Parse("bx-market:v2/BYBIT/BTCUSDT"),
    ];

    private readonly decimal[] _prices = new decimal[3];
    private readonly long[] _stamps = new long[3];
    private Instrument[] _assets = [];
    private VenuePanel? _history;
    private long _previous;
    private bool _seeded;
    private bool _repairAttempted;
    private bool _halt;

    public RouterStrategy(RouterConfig config) : base(config)
    {
        if (config.Clip <= 0m || config.MaxPerVenue < config.CorePerVenue + config.Clip ||
            config.MaxPerVenue > 2m * config.CorePerVenue || config.CashFloor < 0m || config.ZThreshold <= 0m ||
            config.WindDown.Value <= 0 || config.CorePerVenue % 0.00001m != 0m || config.Clip % 0.00001m != 0m)
        {
            throw new ArgumentException("Require funded inventory, common trading lots and positive limits.", nameof(config));
        }
    }

    protected override void OnStart()
    {
        if (RunningIn != TradingEnvironment.Backtest)
        {
            throw new InvalidOperationException("Requires three dedicated synchronous backtest accounts.");
        }
        _assets = Keys.Select(k => Cache.Instrument(k) ?? throw new InvalidOperationException($"Missing {k}")).ToArray();
        _history = new VenuePanel(_assets.Select(a => a.MakerFee).ToArray());
        foreach (MarketKey key in Keys)
        {
            SubscribeBars(new CandleSeries(key, new SamplingRule(4, SamplingMethod.Hour, PriceType.Last)));
        }
    }

    protected override void OnBar(Bar bar)
    {
        int index = Array.IndexOf(Keys, bar.CandleSeries.MarketKey);
        long t = bar.EventTime.Value;
        if (_history is null || index < 0 || t <= _stamps[index])
        {
            return;
        }
        _prices[index] = bar.Close.Value;
        _stamps[index] = t;
        if (_stamps.Any(stamp => stamp != t))
        {
            return;
        }

        // Every local matching engine has completed the bar before the previous quotes are withdrawn.
        foreach (var order in Cache.OrdersOpen(strategyId: StrategyId).ToArray())
        {
            CancelOrder(order);
        }

        _halt |= t >= Config.WindDown.Value || (_previous != 0 && t - _previous != 4 * UnixNanos.NanosPerHour);
        _previous = t;
        if (_halt)
        {
            Flatten();
            return;
        }
        if (_history.Ready)
        {
            Route(_history);
        }
        _history.Record(_prices);
    }

    private void Route(VenuePanel history)
    {
        if (!_seeded)
        {
            // The hold control buys the same lots. Routing can change how much each venue sells at the cutoff.
            for (int i = 0; i < Keys.Length; i++)
            {
                if (!CanTrade(i, Config.CorePerVenue, MarketPrice(i, true), _assets[i].TakerFee, seed: true))
                {
                    _halt = true;
                    Flatten();
                    return;
                }
                Send(i, Config.CorePerVenue);
            }
            _seeded = true;
            return;
        }

        decimal missing = 3m * Config.CorePerVenue - Enumerable.Range(0, 3).Sum(Held);
        if (missing != 0m)
        {
            Repair(missing);
            return;
        }
        _repairAttempted = false;
        VenuePanel.Frame frame = new(_prices);
        if (!Config.EnableRouting || Math.Abs(frame.Mid / history.Anchor - 1m) > 0.08m)
        {
            return;
        }

        // The median venue can compete against either extreme. Favor unusual, profitable
        // quoted spreads, breaking economic ties by inventory headroom and stable key order.
        decimal cushion = history.Cushion();
        RoutePair? best = null;
        for (int bid = 0; bid < 3; bid++)
        {
            for (int ask = 0; ask < 3; ask++)
            {
                if (_prices[bid] > frame.Mid || _prices[ask] < frame.Mid || _prices[bid] >= _prices[ask])
                {
                    continue;
                }

                decimal z = history.Surprise(frame, bid, ask);
                if (z < Config.ZThreshold)
                {
                    continue;
                }

                decimal buy = Passive(bid, true, _assets[bid].MakerFee + cushion);
                decimal sell = Passive(ask, false, _assets[ask].MakerFee + cushion);
                decimal edge = 10000m * (sell * (1m - _assets[ask].MakerFee) - buy * (1m + _assets[bid].MakerFee)) / frame.Mid;
                if (edge < 6m || !CanTrade(bid, Config.Clip, buy, _assets[bid].MakerFee) ||
                    !CanTrade(ask, -Config.Clip, sell, _assets[ask].MakerFee))
                {
                    continue;
                }

                decimal score = edge * z;
                decimal room = Held(ask) - Held(bid);
                if (best is null || score > best.Score || (score == best.Score && room > best.Room))
                {
                    best = new RoutePair(bid, ask, buy, sell, score, room);
                }
            }
        }

        if (best is not null)
        {
            Send(best.Bid, Config.Clip, best.Buy);
            Send(best.Ask, -Config.Clip, best.Sell);
        }
    }

    private void Repair(decimal delta)
    {
        // Replace only the deviation from the aggregate core. The third venue is eligible too.
        bool buy = delta > 0m;
        int choice = -1;
        decimal bestCost = decimal.MaxValue;
        decimal price = 0m;
        for (int i = 0; i < 3; i++)
        {
            decimal px = _repairAttempted ? MarketPrice(i, buy) : Passive(i, buy, 0.0003m);
            decimal rate = _repairAttempted ? _assets[i].TakerFee : _assets[i].MakerFee;
            decimal cost = buy ? px * (1m + rate) : -px * (1m - rate);
            if (cost < bestCost && CanTrade(i, delta, px, rate))
            {
                choice = i;
                bestCost = cost;
                price = px;
            }
        }
        if (choice < 0 || Math.Abs(delta) > Config.Clip)
        {
            _halt = true;
            Flatten();
            return;
        }
        Send(choice, delta, _repairAttempted ? null : price);
        _repairAttempted = true;
    }

    private decimal Held(int i) =>
        Cache.PositionsOpen(marketKey: Keys[i], strategyId: StrategyId).Sum(p => p.SignedQuantity);

    private bool CanTrade(int i, decimal delta, decimal px, decimal fee, bool seed = false)
    {
        decimal projected = Held(i) + delta;
        decimal min = seed ? 0m : 2m * Config.CorePerVenue - Config.MaxPerVenue;
        var wallet = Cache.AccountForVenue(Keys[i].Venue);
        return projected >= min && projected <= Config.MaxPerVenue &&
            (delta < 0m
                ? wallet?.BalanceFree(Currencies.BTC)?.Amount >= -delta
                : wallet?.BalanceFree(Currencies.USDT)?.Amount >= Config.CashFloor + delta * px * (1m + fee));
    }

    private decimal MarketPrice(int i, bool buy) => _prices[i] + (buy ? 1m : -1m) * _assets[i].PriceIncrement.Value;

    private decimal Passive(int i, bool buy, decimal distance)
    {
        decimal tick = _assets[i].PriceIncrement.Value;
        decimal ticks = _prices[i] * (buy ? 1m - distance : 1m + distance) / tick;
        return (buy ? decimal.Floor(ticks) : decimal.Ceiling(ticks)) * tick;
    }

    private void Send(int i, decimal delta, decimal? limit = null)
    {
        OrderSide side = delta > 0m ? OrderSide.Buy : OrderSide.Sell;
        Quantity amount = _assets[i].MakeQuantity(Math.Abs(delta));
        if (limit is { } price)
        {
            SubmitOrder(OrderFactory.Limit(Keys[i], side, amount, _assets[i].MakePrice(price), postOnly: true));
        }
        else
        {
            SubmitOrder(OrderFactory.Market(Keys[i], side, amount, TimeInForce.Fok));
        }
    }

    private void Flatten()
    {
        for (int i = 0; i < 3; i++)
        {
            if (Held(i) > 0m)
            {
                Send(i, -Held(i));
            }
        }
    }

    private sealed record RoutePair(int Bid, int Ask, decimal Buy, decimal Sell, decimal Score, decimal Room);
}
