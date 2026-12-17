using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace RegimeGuardedTrend;

/// <summary>
/// Configuration for <see cref="RegimeGuardedTrend"/>. Defaults are the values
/// the reported backtest ran with; every threshold is a fraction of price
/// unless its name says otherwise.
/// </summary>
public sealed record RegimeGuardedTrendConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int FastPeriod { get; init; } = 10;

    public int SlowPeriod { get; init; } = 30;

    public int AtrPeriod { get; init; } = 14;

    /// <summary>Bars the slow EMA is compared across to judge its slope.</summary>
    public int SlopeLookback { get; init; } = 10;

    /// <summary>Minimum (fast - slow) / close before an entry is considered.</summary>
    public decimal MinTrendSeparation { get; init; } = 0.0012m;

    /// <summary>Minimum ATR / close: below this the expected move cannot pay the fee.</summary>
    public decimal MinAtrFraction { get; init; } = 0.0003m;

    /// <summary>Maximum ATR / close: above this the regime is too disorderly to size.</summary>
    public decimal MaxAtrFraction { get; init; } = 0.0035m;

    /// <summary>Bars to stay flat after any exit before a new entry is allowed.</summary>
    public int CooldownBars { get; init; } = 60;

    /// <summary>Hard stop distance below entry, in ATRs. Also the sizing divisor.</summary>
    public decimal StopAtrMultiple { get; init; } = 2m;

    /// <summary>Trailing stop distance below the peak close, in ATRs.</summary>
    public decimal TrailingAtrMultiple { get; init; } = 2.5m;

    /// <summary>
    /// Fraction of the quote-currency balance the hard stop may lose on one
    /// trade. 0.00005 of a 1,000,000 USDT balance risks 50 USDT per trade.
    /// </summary>
    public decimal RiskFraction { get; init; } = 0.00005m;

    /// <summary>Hard quantity cap, however small the ATR gets.</summary>
    public decimal MaxTradeSize { get; init; } = 0.5m;
}

/// <summary>
/// Long-only trend strategy that refuses most EMA crosses. See
/// <see cref="RegimeGuard"/> for the entry and exit rules; this class only
/// wires them to the engine: indicators in, one market order out, at most
/// one open position, flat on stop.
/// </summary>
public sealed class RegimeGuardedTrend : Strategy<RegimeGuardedTrendConfig>
{
    private readonly ExponentialMovingAverage _fast;
    private readonly ExponentialMovingAverage _slow;
    private readonly AverageTrueRange _atr;
    private readonly Queue<decimal> _slowHistory = new();
    private Instrument? _instrument;
    private int _barsSinceExit;
    private decimal _entryPrice;
    private decimal _peakClose;
    private bool _entryPending;

    public RegimeGuardedTrend(RegimeGuardedTrendConfig config)
        : base(config)
    {
        _fast = new ExponentialMovingAverage(config.FastPeriod);
        _slow = new ExponentialMovingAverage(config.SlowPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);

        // Start cooled down, so the first qualifying regime may enter.
        _barsSinceExit = config.CooldownBars;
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
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || !_fast.IsInitialized || !_slow.IsInitialized || !_atr.IsInitialized)
        {
            return;
        }

        _slowHistory.Enqueue(_slow.Value);
        while (_slowHistory.Count > Config.SlopeLookback + 1)
        {
            _slowHistory.Dequeue();
        }

        decimal slope = _slowHistory.Count > Config.SlopeLookback
            ? _slow.Value - _slowHistory.Peek()
            : 0m;

        bool isLong = Portfolio.IsNetLong(Config.MarketKey);
        if (isLong)
        {
            _entryPending = false;
            _peakClose = Math.Max(_peakClose, bar.Close.Value);
            if (_entryPrice <= 0m)
            {
                _entryPrice = bar.Close.Value;
            }
        }
        else
        {
            _barsSinceExit++;
            _entryPrice = 0m;
            _peakClose = 0m;
        }

        GuardInput input = new(
            Close: bar.Close.Value,
            FastEma: _fast.Value,
            SlowEma: _slow.Value,
            SlowEmaSlope: slope,
            Atr: _atr.Value,
            IsLong: isLong,
            EntryPrice: _entryPrice,
            PeakClose: _peakClose,
            BarsSinceExit: _barsSinceExit);
        GuardParameters parameters = new(
            MinTrendSeparation: Config.MinTrendSeparation,
            MinAtrFraction: Config.MinAtrFraction,
            MaxAtrFraction: Config.MaxAtrFraction,
            CooldownBars: Config.CooldownBars,
            StopAtrMultiple: Config.StopAtrMultiple,
            TrailingAtrMultiple: Config.TrailingAtrMultiple);

        (GuardDecision decision, string reason) = RegimeGuard.Evaluate(input, parameters);
        switch (decision)
        {
            case GuardDecision.Enter when !_entryPending:
                Enter(bar, reason);
                break;
            case GuardDecision.Exit:
                Log.LogInformation("Exit at {Close}: {Reason}", bar.Close, reason);
                CloseAllPositions(Config.MarketKey);
                _barsSinceExit = 0;
                break;
            default:
                break;
        }
    }

    private void Enter(Bar bar, string reason)
    {
        if (_instrument is null)
        {
            return;
        }

        decimal quoteBalance = Portfolio.Account(Config.MarketKey.Venue)
            ?.BalanceTotal(_instrument.QuoteCurrency)?.Amount ?? 0m;
        decimal riskBudget = quoteBalance * Config.RiskFraction;
        decimal quantity = RegimeGuard.SizeFromRisk(
            riskBudget, _atr.Value, Config.StopAtrMultiple, Config.MaxTradeSize);
        if (quantity <= 0m)
        {
            Log.LogWarning("Entry skipped: risk budget {RiskBudget} sizes to zero", riskBudget);
            return;
        }

        _entryPrice = bar.Close.Value;
        _peakClose = bar.Close.Value;
        _entryPending = true;
        Log.LogInformation(
            "Enter {Quantity} at {Close}: {Reason} (ATR {Atr}, risk budget {RiskBudget})",
            quantity, bar.Close, reason, _atr.Value, riskBudget);
        SubmitOrder(OrderFactory.Market(
            Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(quantity)));
    }

    protected override void OnOrderFilled(OrderFilled e) =>
        Log.LogInformation("Filled {Side} {Qty} @ {Px} ({Liquidity})", e.OrderSide, e.LastQty, e.LastPx, e.LiquiditySide);

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }
}

/// <summary>
/// Makes the strategy discoverable when this assembly is loaded through
/// <c>--plugins</c>. The strategy itself is referenced by type name through
/// the built-in importable provider, exactly like the bundled examples.
/// </summary>
public sealed class RegimeGuardedTrendPlugin : IPlugin
{
    public string Id => "ymamacat-lgtm.regime-guarded-trend";

    public string Version => typeof(RegimeGuardedTrendPlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
    }
}
