using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Kkvlove.SmaVolGate;

public sealed record SmaVolGateConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int FastPeriod { get; init; } = 3;

    public int SlowPeriod { get; init; } = 10;

    /// <summary>Bars of log returns in the realized-volatility window.</summary>
    public int VolWindow { get; init; } = 20;

    /// <summary>Entry is blocked while realized volatility exceeds this cap (0.0115 = 1.15%).</summary>
    public decimal VolCap { get; init; } = 0.0115m;

    /// <summary>Fixed stop-loss distance from the entry price (0.08 = 8%, non-trailing).</summary>
    public decimal StopPct { get; init; } = 0.08m;

    public decimal TradeSize { get; init; } = 0.1m;
}

/// <summary>
/// Long-only SMA(3/10) trend shell with a fixed realized-volatility entry gate
/// and an 8% fixed stop. Entry requires fast SMA above slow SMA and the
/// population stdev of the last 20 daily log returns at or below 1.15%.
/// Exit on fast SMA at or below slow SMA, or on a close 8% below entry.
/// The strict fixed cap is a known limitation: in diagnostics it produced
/// zero trades on ETH; the submitted run is BTC/USDT daily bars.
/// </summary>
public sealed class SmaVolGate : Strategy<SmaVolGateConfig>
{
    private readonly SimpleMovingAverage _fast;
    private readonly SimpleMovingAverage _slow;
    private readonly Queue<double> _closes = new();
    private Instrument? _instrument;
    private decimal? _entryPrice;

    public SmaVolGate(SmaVolGateConfig config)
        : base(config)
    {
        _fast = new SimpleMovingAverage(config.FastPeriod);
        _slow = new SimpleMovingAverage(config.SlowPeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found; stopping", Config.MarketKey);
            Stop();
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _fast);
        RegisterIndicatorForBars(Config.CandleSeries, _slow);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        decimal close = bar.Close.Value;
        _closes.Enqueue((double)close);
        while (_closes.Count > Config.VolWindow + 1)
        {
            _closes.Dequeue();
        }

        if (!_fast.IsInitialized || !_slow.IsInitialized || _instrument is null)
        {
            return;
        }

        bool trendUp = _fast.Value > _slow.Value;
        bool isLong = Portfolio.IsNetLong(Config.MarketKey);

        if (isLong)
        {
            bool stopped = _entryPrice is decimal entry && close < entry * (1m - Config.StopPct);
            if (!trendUp || stopped)
            {
                CloseAllPositions(Config.MarketKey);
                _entryPrice = null;
            }

            return;
        }

        if (trendUp && Portfolio.IsFlat(Config.MarketKey) && RealizedVol() is double vol && vol <= (double)Config.VolCap)
        {
            _entryPrice = close;
            SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(Config.TradeSize)));
        }
    }

    /// <summary>Population stdev of the last VolWindow log returns, or null until the window fills.</summary>
    private double? RealizedVol()
    {
        if (_closes.Count < Config.VolWindow + 1)
        {
            return null;
        }

        double[] closes = _closes.ToArray();
        var returns = new double[Config.VolWindow];
        for (int i = 0; i < Config.VolWindow; i++)
        {
            returns[i] = Math.Log(closes[i + 1] / closes[i]);
        }

        double mean = returns.Average();
        double variance = returns.Sum(r => (r - mean) * (r - mean)) / returns.Length;
        return Math.Sqrt(variance);
    }

    protected override void OnOrderFilled(OrderFilled e) =>
        Log.LogInformation("Filled {Side} {Qty} @ {Px} ({Liquidity})", e.OrderSide, e.LastQty, e.LastPx, e.LiquiditySide);

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }
}

/// <summary>Makes the strategy discoverable when the built assembly is loaded with --plugins.</summary>
public sealed class SmaVolGatePlugin : IPlugin
{
    public string Id => "kkvlove.sma-vol-gate";

    public string Version => typeof(SmaVolGatePlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
    }
}
