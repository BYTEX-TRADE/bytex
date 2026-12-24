using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace VolumeReclaim;

public sealed class ReclaimPlugin : IPlugin
{
    public string Id => "cncpyro.volume-reclaim";
    public string Version => "2.0.0";
    public void Register(IPluginRegistry registry) { } // Resolved by type through bytex.importable.
}

public sealed record ReclaimConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }
    public required CandleSeries CandleSeries { get; init; }
    public required long ExitAt { get; init; }
    public bool Weighted { get; init; } = true;
    public int BarMinutes { get; init; } = 360;
    public int WeekBars { get; init; } = 28;
}

public sealed class Reclaim(ReclaimConfig config) : Strategy<ReclaimConfig>(config)
{
    private const long Interval = 6 * UnixNanos.NanosPerHour;
    private const long Day = 4 * Interval;
    private readonly long _end = UnixNanos.FromSeconds(config.ExitAt).Value;
    private Auction _signal = new(config.WeekBars, config.Weighted);
    private readonly long _step = config.BarMinutes * (UnixNanos.NanosPerHour / 60);
    private Bucket _bucket = new(config.BarMinutes);
    private Ticket? _queued;
    private long _route;
    private Instrument? _pair;
    private Order? _entry;
    private Order? _stop;
    private decimal _floor;
    private long _last;
    private long _blockedUntil;
    private bool _flatten;

    protected override void OnStart()
    {
        string market = Config.MarketKey.ToString();
        string timing = Config.BarMinutes switch
        {
            360 => "hour/6",
            60 => "hour/1",
            15 => "minute/15",
            _ => throw new InvalidOperationException("Unsupported bar size."),
        };
        if (market is not ("bx-market:v2/SIM/BTCUSD" or "bx-market:v2/SIM/ETHUSD") ||
            Config.CandleSeries.ToString() != "bx-candle:v2/SIM/" + market.Split('/')[2] + "/" + timing + "/last/provider" ||
            Config.WeekBars is < 24 or > 32 || _end % Day != 0)
        {
            throw new InvalidOperationException("Expected supported SIM spot bars and a UTC end date.");
        }

        _pair = Cache.Instrument(Config.MarketKey) ?? throw new InvalidOperationException("Missing instrument.");
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _signal = new Auction(Config.WeekBars, Config.Weighted);
        _bucket = new Bucket(Config.BarMinutes);
        _queued = null;
        _route = 0;
        _entry = _stop = null;
        _floor = 0m;
        _last = _blockedUntil = 0;
        _flatten = false;
    }

    private void Flatten()
    {
        _flatten = true;
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }

    protected override void OnBar(Bar bar)
    {
        if (_pair is null || bar.CandleSeries != Config.CandleSeries || bar.IsRevision)
        {
            return;
        }

        long now = bar.EventTime.Value;
        if (now % _step != 0 || (_last != 0 && now - _last != _step) ||
            (_last == 0 && (now - _step) % Day != 0))
        {
            throw new InvalidDataException("Expected contiguous UTC bars starting at midnight.");
        }

        _last = now;
        if (_bucket.Add(new Candle(bar.Low.Value, bar.Close.Value, bar.Volume.Value)) is { } sample)
        {
            _signal.Add(sample);
        }
        if (now >= _end)
        {
            Flatten();
            return;
        }

        var key = Config.MarketKey;
        var pos = Cache.PositionsOpen(marketKey: key, strategyId: StrategyId).SingleOrDefault();
        bool decision = now % Day == 0;
        if (pos is not null)
        {
            // SIM matches the next bell before dispatching its completed bar.
            // Protect the filled quantity, never the requested quantity.
            if (!pos.IsLong || _flatten || _entry is null || !_entry.IsClosed ||
                _floor <= 0m || bar.Close.Value <= _floor)
            {
                Flatten();
                return;
            }

            if (_stop is null)
            {
                _stop = OrderFactory.StopMarket(key, OrderSide.Sell, pos.Quantity,
                    _pair.MakePrice(_floor), TriggerType.LastPrice, reduceOnly: true);
                SubmitOrder(_stop, pos.Id);
            }
            else if (decision && _signal.Observe() is { } view)
            {
                decimal next = Auction.Ratchet(_floor, view.Low);
                if (next >= bar.Close.Value)
                {
                    Flatten();
                    return;
                }

                if (next > _floor && _stop.IsOpen)
                {
                    _floor = next;
                    ModifyOrder(_stop, triggerPrice: _pair.MakePrice(next));
                }
            }

            // This example uses synchronous SIM. A denied, missing, stale or
            // undersized guard ends exposure instead of silently taking more risk.
            if (!_stop.IsOpen || _stop.LeavesQuantity.Value != pos.Quantity.Value ||
                _stop.TriggerPrice?.Value != _floor)
            {
                Flatten();
            }

            return;
        }

        if (_entry is not null || _stop is not null || _flatten)
        {
            if (_entry is { IsClosed: false } || _stop is { IsClosed: false })
            {
                CancelAllOrders(key);
            }

            _entry = _stop = null;
            _floor = 0m;
            _flatten = false;
            _blockedUntil = now + Day;
        }

        if (_queued is { } pending)
        {
            if (now == _route)
            {
                Place(pending);
                _queued = null;
            }

            return;
        }

        if (!decision || now <= _blockedUntil || now >= _end - 2 * Interval ||
            Cache.OrdersOpen(marketKey: key, strategyId: StrategyId).Count != 0 ||
            Cache.OrdersInflight(marketKey: key, strategyId: StrategyId).Count != 0 ||
            _signal.Observe() is not { Qualified: true } input ||
            Auction.Size(input.Price, input.Low) is not { } ticket)
        {
            return;
        }

        // Freeze at midnight. A Bytex closing order lasts exactly one input bar.
        // On finer feeds stage the same ticket one input bar before 06:00 UTC.
        _route = now + Interval - _step;
        if (_route == now)
        {
            Place(ticket);
        }
        else
        {
            _queued = ticket;
        }
    }

    private void Place(Ticket ticket)
    {
        var key = Config.MarketKey;
        _floor = ticket.Stop;
        _entry = OrderFactory.Limit(key, OrderSide.Buy, _pair!.MakeQuantity(ticket.Quantity),
            _pair.MakePrice(ticket.Ceiling), TimeInForce.AtTheClose);
        SubmitOrder(_entry);
    }

    protected override void OnStop()
    {
        if (_pair is not null)
        {
            Flatten();
        }
    }
}
