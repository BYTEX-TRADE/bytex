using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.VarianceRatioRegime;

public sealed record VarianceRatioRegimeConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>One-bar returns in the variance-ratio sample (n). 180 four-hour bars = 30 days.</summary>
    public int RatioWindow { get; init; } = 180;

    /// <summary>Aggregation horizon of the variance ratio in bars (q). 6 four-hour bars = one day.</summary>
    public int RatioHorizon { get; init; } = 6;

    /// <summary>The variance-ratio z needed before a breakout may be taken, and (negated) the z that ends a trade.</summary>
    public decimal RegimeZ { get; init; } = 1.0m;

    /// <summary>
    /// Share of <see cref="RiskFraction"/> used for a breakout while the ratio is not significant
    /// (|z| below <see cref="RegimeZ"/>). 0 trades only confirmed trends; 1 ignores the ratio there.
    /// </summary>
    public decimal NeutralRiskScale { get; init; } = 0.5m;

    /// <summary>
    /// Share of <see cref="RiskFraction"/> used for a breakout while the ratio is significantly
    /// mean-reverting (z at or below -<see cref="RegimeZ"/>). Below 1, the same reading also ends
    /// an open trade. Setting this and <see cref="NeutralRiskScale"/> to 1 is the control run: a
    /// plain breakout that ignores the ratio.
    /// </summary>
    public decimal MeanRevertingRiskScale { get; init; } = 0m;

    /// <summary>A breakout is a close at or above the highest high of this many previous bars.</summary>
    public int BreakoutBars { get; init; } = 6;

    /// <summary>The close must also be above this EMA.</summary>
    public int TrendEmaPeriod { get; init; } = 100;

    public int AtrPeriod { get; init; } = 14;

    /// <summary>Chandelier stop in ATR multiples below the highest high since entry; also the initial risk.</summary>
    public decimal StopAtr { get; init; } = 3m;

    /// <summary>Fraction of closed-trade equity lost if the initial stop is hit (0.01 = 1%).</summary>
    public decimal RiskFraction { get; init; } = 0.01m;

    /// <summary>Largest position as a fraction of closed-trade equity. Spot, no leverage.</summary>
    public decimal MaxNotionalFraction { get; init; } = 0.9m;

    /// <summary>Drawdown of closed-trade equity from its peak at which risk per trade is halved.</summary>
    public decimal HalveRiskDrawdown { get; init; } = 0.10m;

    /// <summary>Drawdown of closed-trade equity from its peak at which the strategy stops opening trades.</summary>
    public decimal HaltDrawdown { get; init; } = 0.20m;
}

/// <summary>
/// A long-only breakout whose risk is set by a rolling Lo-MacKinlay variance ratio. When the
/// multi-bar variance is larger than the sum of its one-bar variances, moves tend to continue and
/// a breakout gets full risk; when the ratio is not significant it gets a reduced share; when the
/// ratio says moves snap back it is skipped, and an open trade is closed.
/// Exits on an ATR chandelier or that regime flip.
/// Sized from a fixed fraction of closed-trade equity, with a drawdown brake.
/// </summary>
public sealed class VarianceRatioRegime : Strategy<VarianceRatioRegimeConfig>
{
    private readonly VarianceRatio _ratio;
    private readonly ExponentialMovingAverage _trendEma;
    private readonly AverageTrueRange _atr;
    private readonly Queue<decimal> _recentHighs = new();

    private Instrument? _instrument;
    private bool _awaitingFill;
    private bool _inTrade;
    private decimal _highestSinceEntry;
    private decimal _peakEquity;
    private bool _halted;

    public VarianceRatioRegime(VarianceRatioRegimeConfig config)
        : base(config)
    {
        _ratio = new VarianceRatio(config.RatioWindow, config.RatioHorizon);
        _trendEma = new ExponentialMovingAverage(config.TrendEmaPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _trendEma);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        decimal close = bar.Close.Value;
        _ratio.Update(close);

        // The breakout level is the highest high of the bars before this one.
        decimal priorHigh = HighestOfRecent();
        bool breakoutReady = _recentHighs.Count >= Config.BreakoutBars;
        Remember(bar.High.Value);

        if (_instrument is null || _awaitingFill || !_ratio.IsReady || !_trendEma.IsInitialized || !_atr.IsInitialized)
        {
            return;
        }

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            ManageOpenTrade(bar, close);
        }
        else if (Portfolio.IsFlat(Config.MarketKey))
        {
            _inTrade = false;
            if (breakoutReady)
            {
                TryEnter(bar, close, priorHigh);
            }
        }
    }

    private void ManageOpenTrade(Bar bar, decimal close)
    {
        string? reason = null;
        if (!_inTrade)
        {
            // A long this run did not open (for example after a restart): do not guess, flatten.
            reason = "unknown-position";
        }
        else
        {
            _highestSinceEntry = Math.Max(_highestSinceEntry, bar.High.Value);
            if (close < _highestSinceEntry - (Config.StopAtr * _atr.Value))
            {
                reason = "chandelier";
            }
            else if (Config.MeanRevertingRiskScale < 1m && _ratio.ZScore <= -Config.RegimeZ)
            {
                reason = "regime-flip";
            }
        }

        if (reason is null)
        {
            return;
        }

        Log.LogInformation("Exit ({Reason}) at {Close}: VR {Ratio:F3}, z {Z:F2}", reason, close, _ratio.Ratio, _ratio.ZScore);

        // Set before submitting: a backtest venue can fill inside the call.
        _awaitingFill = true;
        CloseAllPositions(Config.MarketKey, tags: [reason]);
    }

    private void TryEnter(Bar bar, decimal close, decimal priorHigh)
    {
        bool breakout = close >= priorHigh && close > _trendEma.Value && _ratio.RecentMove > 0m;
        decimal regimeScale = RegimeRiskScale();
        if (!breakout || regimeScale <= 0m)
        {
            return;
        }

        decimal? equity = ClosedTradeEquity();
        if (equity is null || equity <= 0m)
        {
            return;
        }

        _peakEquity = Math.Max(_peakEquity, equity.Value);
        decimal drawdown = 1m - (equity.Value / _peakEquity);
        if (!_halted && drawdown >= Config.HaltDrawdown)
        {
            _halted = true;
            Log.LogWarning("Closed-trade drawdown {Drawdown:P1} reached the halt level; no new trades.", drawdown);
        }

        if (_halted)
        {
            return;
        }

        decimal riskFraction = Config.RiskFraction * regimeScale;
        if (drawdown >= Config.HalveRiskDrawdown)
        {
            riskFraction /= 2m;
        }

        decimal stopDistance = Config.StopAtr * _atr.Value;
        if (stopDistance <= 0m)
        {
            return;
        }

        decimal riskSize = equity.Value * riskFraction / stopDistance;
        decimal notionalSize = equity.Value * Config.MaxNotionalFraction / close;
        Quantity quantity = _instrument!.MakeQuantity(Math.Min(riskSize, notionalSize));
        if (quantity.Value <= 0m || (_instrument.MinQuantity is { } min && quantity.Value < min.Value))
        {
            return;
        }

        _inTrade = true;
        _highestSinceEntry = Math.Max(bar.High.Value, close);

        Log.LogInformation(
            "Enter {Qty} at {Close}: VR {Ratio:F3}, z {Z:F2}, risk {Risk:P2} of {Equity}",
            quantity, close, _ratio.Ratio, _ratio.ZScore, riskFraction, equity.Value);

        // Set before submitting: a backtest venue can fill inside the call.
        _awaitingFill = true;
        SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, quantity, tags: ["vr-breakout"]));
    }

    /// <summary>The share of the base risk the current variance-ratio reading allows.</summary>
    private decimal RegimeRiskScale()
    {
        decimal z = _ratio.ZScore;
        if (z >= Config.RegimeZ)
        {
            return 1m;
        }

        return z <= -Config.RegimeZ ? Config.MeanRevertingRiskScale : Config.NeutralRiskScale;
    }

    /// <summary>
    /// Equity in the quote currency while flat. The strategy only sizes a trade when it holds no
    /// position, so on a cash account the quote balance is the whole closed-trade equity.
    /// </summary>
    private decimal? ClosedTradeEquity()
    {
        var account = Portfolio.Account(Config.MarketKey.Venue);
        return account?.Balance(_instrument!.QuoteCurrency)?.Total.Amount;
    }

    private void Remember(decimal high)
    {
        _recentHighs.Enqueue(high);
        while (_recentHighs.Count > Config.BreakoutBars)
        {
            _recentHighs.Dequeue();
        }
    }

    private decimal HighestOfRecent()
    {
        decimal highest = 0m;
        foreach (decimal high in _recentHighs)
        {
            highest = Math.Max(highest, high);
        }

        return highest;
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        _awaitingFill = false;
        base.OnOrderFilled(e);
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        _awaitingFill = false;
        Log.LogWarning("Order rejected: {Reason}", e.Reason);
        base.OnOrderRejected(e);
    }

    protected override void OnOrderDenied(OrderDenied e)
    {
        _awaitingFill = false;
        Log.LogWarning("Order denied: {Reason}", e.Reason);
        base.OnOrderDenied(e);
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }
}
