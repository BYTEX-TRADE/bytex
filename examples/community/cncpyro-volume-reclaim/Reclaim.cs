using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace VolumeReclaim;

public sealed class ReclaimPlugin : IPlugin
{
    public string Id => "cncpyro.volume-reclaim";
    public string Version => "1.0.0";
    public void Register(IPluginRegistry registry) { } // bytex.importable resolves the loaded strategy by type.
}

public sealed record ReclaimConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }
    public required CandleSeries CandleSeries { get; init; }
    public decimal NotionalCap { get; init; } = 300m;
    public required long ExitAt { get; init; }
    public bool RequireTurnover { get; init; } = true;
}

public sealed class Reclaim(ReclaimConfig config) : Strategy<ReclaimConfig>(config)
{
    private const long Interval = 6 * UnixNanos.NanosPerHour;
    private readonly long _end = UnixNanos.FromSeconds(config.ExitAt).Value;
    private Auction _auction = new(config.RequireTurnover, config.NotionalCap);
    private Instrument? _pair;
    private Ticket? _next;
    private Ticket? _sent;
    private long _last;
    private int _held;
    private bool _closing;
    private int _cooldown;

    protected override void OnStart()
    {
        if (Config.MarketKey.ToString() != "bx-market:v2/SIM/BTCUSD" ||
            Config.CandleSeries.ToString() != "bx-candle:v2/SIM/BTCUSD/hour/6/last/provider")
        {
            throw new InvalidOperationException("Use only the simulated BTCUSD six-hour series.");
        }

        if (Config.NotionalCap is <= 0m or > 1_200m)
        {
            throw new InvalidOperationException("Notional cap must be positive and at most 1,200 USD.");
        }

        _pair = Cache.Instrument(Config.MarketKey) ?? throw new InvalidOperationException("Missing BTCUSD catalog.");
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _auction = new Auction(Config.RequireTurnover, Config.NotionalCap);
        _next = _sent = null;
        _last = _held = _cooldown = 0;
        _closing = false;
    }

    protected override void OnBar(Bar bar)
    {
        if (_pair is null || bar.CandleSeries != Config.CandleSeries || bar.IsRevision)
        {
            return;
        }

        long now = bar.EventTime.Value;
        if (_last != 0 && now - _last != Interval)
        {
            throw new InvalidDataException("Expected contiguous six-hour bars.");
        }

        _last = now;
        bool working = Cache.OrdersOpen(marketKey: Config.MarketKey, strategyId: StrategyId).Count != 0 ||
                       Cache.OrdersInflight(marketKey: Config.MarketKey, strategyId: StrategyId).Count != 0;
        bool longPosition = Portfolio.IsNetLong(Config.MarketKey);
        Ticket? execute = _next;
        _next = null;
        if (!longPosition && !working && _sent.HasValue)
        {
            // Flat after an exit, denial or rejection. Never infer a position from submission.
            _sent = null;
            _closing = false;
            _cooldown = 4;
        }

        bool available = !working && !longPosition && !execute.HasValue && _cooldown == 0 && now < _end - 2 * Interval;
        _next = _auction.Observe(new Candle(bar.Low.Value, bar.Close.Value, bar.Volume.Value), available);
        _cooldown = Math.Max(0, _cooldown - 1);
        if (working)
        {
            return;
        }

        // Decisions from bar n are routed at n+1. Only the known end of the
        // experiment can force an immediate close. Never size with the fill bar.
        if (longPosition)
        {
            if (_closing || now >= _end || _sent is not { } plan)
            {
                _closing = true;
                CloseAllPositions(Config.MarketKey);
                return;
            }

            _held++;
            _closing = ShouldExit(plan, bar.Close.Value, _held);
        }
        else if (execute is { } ticket && now < _end && Portfolio.IsFlat(Config.MarketKey))
        {
            _sent = ticket;
            _held = 0;
            SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _pair.MakeQuantity(ticket.Quantity)));
        }
    }

    internal static bool ShouldExit(Ticket plan, decimal close, int bars) =>
        close <= plan.Stop || close >= plan.Target || bars >= 11;

    protected override void OnStop()
    {
        if (_pair is not null)
        {
            CancelAllOrders(Config.MarketKey);
            CloseAllPositions(Config.MarketKey);
        }
    }
}
