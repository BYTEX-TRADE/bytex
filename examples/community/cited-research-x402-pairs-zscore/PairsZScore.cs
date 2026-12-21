using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace StarryuB.PairsZScore;

/// <summary>
/// Configuration for <see cref="PairsZScore"/>.
/// </summary>
public sealed record PairsZScoreConfig : StrategyConfig
{
    /// <summary>The leg whose price is traded.</summary>
    public required MarketKey LegAMarketKey { get; init; }

    /// <summary>Bars for the traded leg.</summary>
    public required CandleSeries LegACandleSeries { get; init; }

    /// <summary>The leg the ratio is measured against.</summary>
    public required MarketKey LegBMarketKey { get; init; }

    /// <summary>Bars for the reference leg.</summary>
    public required CandleSeries LegBCandleSeries { get; init; }

    /// <summary>Bars of the ratio used for the mean and the standard deviation.</summary>
    public int Lookback { get; init; } = 120;

    /// <summary>Enter when the ratio is at least this many standard deviations from its mean.</summary>
    public decimal EntryZ { get; init; } = 2m;

    /// <summary>Close when the ratio is back within this many standard deviations of its mean.</summary>
    public decimal ExitZ { get; init; } = 0.3m;

    /// <summary>Close after this many bars of the traded leg, whatever the ratio does.</summary>
    public int MaxHoldBars { get; init; } = 240;

    /// <summary>Size of one entry, in the traded instrument's base quantity.</summary>
    public decimal TradeSize { get; init; } = 0.05m;

    /// <summary>Whether the short side is live.</summary>
    public bool AllowShorts { get; init; } = true;
}

/// <summary>
/// Relative value on one leg. The ratio of two markets is tracked over a rolling window; when it
/// stretches far from its mean the traded leg is taken in the direction that bets on the ratio
/// coming back. The trade closes when the ratio returns, or on a time stop.
/// </summary>
/// <remarks>
/// Only one leg is traded, so the position is directional and carries the market's own drift. The
/// ratio is the entry filter, not a hedge: a real pairs trade would hold both legs at opposite sizes.
/// </remarks>
public sealed class PairsZScore : Strategy<PairsZScoreConfig>
{
    private readonly Queue<decimal> _ratios = new();
    private Instrument? _instrument;
    private decimal _lastCloseA;
    private decimal _lastCloseB;
    private bool _hasA;
    private bool _hasB;
    private UnixNanos _lastBarA;
    private UnixNanos _lastBarB;
    private decimal _position;
    private int _barsInTrade;
    private bool _entryPending;
    private bool _exitPending;

    public PairsZScore(PairsZScoreConfig config)
        : base(config)
    {
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.LegAMarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.LegAMarketKey);
            return;
        }

        SubscribeBars(Config.LegACandleSeries);
        SubscribeBars(Config.LegBCandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        bool isLegA = bar.CandleSeries == Config.LegACandleSeries;

        if (isLegA)
        {
            _lastCloseA = bar.Close.Value;
            _hasA = true;
            _lastBarA = bar.EventTime;
            if (_position != 0m)
            {
                _barsInTrade++;
            }
        }
        else
        {
            _lastCloseB = bar.Close.Value;
            _hasB = true;
            _lastBarB = bar.EventTime;
            return;
        }

        if (!_hasA || !_hasB || _lastCloseB <= 0m)
        {
            return;
        }

        decimal ratio = _lastCloseA / _lastCloseB;
        _ratios.Enqueue(ratio);
        while (_ratios.Count > Config.Lookback)
        {
            _ratios.Dequeue();
        }

        if (_ratios.Count < Config.Lookback)
        {
            return;
        }

        decimal mean = _ratios.Average();
        decimal variance = _ratios.Sum(r => (r - mean) * (r - mean)) / _ratios.Count;
        decimal sd = (decimal)Math.Sqrt((double)variance);
        if (sd <= 0m)
        {
            return;
        }

        decimal z = (ratio - mean) / sd;

        if (_position != 0m)
        {
            bool reverted = Math.Abs(z) <= Config.ExitZ;
            bool timeStop = _barsInTrade >= Config.MaxHoldBars;
            if (!_exitPending && (reverted || timeStop))
            {
                _exitPending = true;
                Log.LogInformation(
                    "Exit {Reason}: z {Z} at bar {Bar}, position {Position}",
                    reverted ? "ratio reverted" : "time stop",
                    z,
                    _barsInTrade,
                    _position);
                CloseAllPositions(Config.LegAMarketKey);
            }

            return;
        }

        if (_entryPending)
        {
            return;
        }

        if (z <= -Config.EntryZ)
        {
            _entryPending = true;
            Log.LogInformation("Entry long leg A: z {Z}", z);
            SubmitOrder(OrderFactory.Market(Config.LegAMarketKey, OrderSide.Buy, _instrument.MakeQuantity(Config.TradeSize)));
        }
        else if (Config.AllowShorts && z >= Config.EntryZ)
        {
            _entryPending = true;
            Log.LogInformation("Entry short leg A: z {Z}", z);
            SubmitOrder(OrderFactory.Market(Config.LegAMarketKey, OrderSide.Sell, _instrument.MakeQuantity(Config.TradeSize)));
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        decimal filled = e.LastQty.Value;
        decimal signed = e.OrderSide == OrderSide.Buy ? filled : -filled;

        if (_position == 0m)
        {
            _position = signed;
            _barsInTrade = 0;
            _entryPending = false;
        }
        else if (Math.Sign(signed) != Math.Sign(_position))
        {
            decimal remaining = _position + signed;
            _position = Math.Abs(remaining) < 0.0000001m ? 0m : remaining;
            if (_position == 0m)
            {
                _barsInTrade = 0;
                _exitPending = false;
            }
        }
        else
        {
            _position += signed;
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        _entryPending = false;
        _exitPending = false;
        base.OnOrderRejected(e);
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        _entryPending = false;
        base.OnOrderCanceled(e);
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.LegAMarketKey);
        CloseAllPositions(Config.LegAMarketKey);
    }
}

/// <summary>
/// Makes the strategy discoverable when the assembly is loaded with --plugins.
/// </summary>
public sealed class PairsZScorePlugin : IPlugin
{
    public string Id => "community.starryub.pairs-zscore";

    public string Version => typeof(PairsZScorePlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
    }
}
