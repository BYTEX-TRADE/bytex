using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace DriftCheck;

public sealed record DriftConfig : StrategyConfig
{
    public required CandleSeries CandleSeries { get; init; }

    public decimal ConcentrationCap { get; init; } = 0.25m;
}

/// <summary>One long position in the simulated BTC/USDT market, with no pyramiding.</summary>
public sealed class DriftStrategy : Strategy<DriftConfig>
{
    private readonly Window _window = new();
    private Instrument? _instrument;
    private long? _last;
    private long _bar;
    private long _opened;
    private long _nextEntry;
    private bool _exiting;

    public DriftStrategy(DriftConfig config) : base(config)
    {
        if (config.ConcentrationCap is <= 0m or > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "The concentration cap must be in (0, 1].");
        }

        if (config.CandleSeries != CandleSeries.Parse("bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider"))
        {
            throw new ArgumentException("Use the one-minute SIM BTCUSDT series.", nameof(config));
        }
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.CandleSeries.MarketKey)
            ?? throw new InvalidOperationException("Load the BTCUSDT sample instrument before starting.");
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        long time = bar.EventTime.Value;
        if (bar.CandleSeries != Config.CandleSeries || bar.IsRevision || time <= _last)
        {
            return;
        }

        bool gap = _last.HasValue && time - _last.Value != UnixNanos.NanosPerMinute;
        _last = time;
        _bar++;
        decimal price = bar.Close.Value;
        if (gap || price <= 0m)
        {
            _window.Clear();
        }

        Signal? signal = price > 0m ? _window.Push(price) : null;
        var market = Config.CandleSeries.MarketKey;
        var positions = Cache.PositionsOpen(marketKey: market, strategyId: StrategyId);
        if (positions.Count > 0 && (signal is null || signal.Value.Exit(price, positions[0].AvgPxOpen, _bar - _opened)))
        {
            // Keep trying to flatten a partial exit even if the signal subsequently recovers.
            _exiting = true;
        }

        if (price <= 0m || Cache.OrdersOpenCount(marketKey: market, strategyId: StrategyId) != 0
            || Cache.OrdersInflight(marketKey: market, strategyId: StrategyId).Count != 0)
        {
            return;
        }

        if (positions.Count > 0)
        {
            if (_exiting)
            {
                ClosePosition(positions[0], timeInForce: TimeInForce.Ioc);
            }

            return;
        }

        if (_bar >= _nextEntry && signal is { } reading && reading.Enter(Config.ConcentrationCap))
        {
            SubmitOrder(OrderFactory.Market(market, OrderSide.Buy, _instrument!.MakeQuantity(0.01m), TimeInForce.Ioc));
        }
    }

    protected override void OnPositionOpened(PositionOpened e) => _opened = _bar;

    protected override void OnPositionClosed(PositionClosed e)
    {
        _exiting = false;
        _nextEntry = _bar + 7;
    }

    protected override void OnOrderRejected(OrderRejected e) => _nextEntry = _bar + 7;

    protected override void OnOrderDenied(OrderDenied e) => _nextEntry = _bar + 7;

    protected override void OnStop()
    {
        CancelAllOrders(Config.CandleSeries.MarketKey);
        CloseAllPositions(Config.CandleSeries.MarketKey);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _window.Clear();
        _last = null;
        _bar = _opened = _nextEntry = 0;
        _exiting = false;
    }
}
