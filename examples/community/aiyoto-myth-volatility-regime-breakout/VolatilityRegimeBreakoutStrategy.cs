using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.VolatilityRegimeBreakout;

/// <summary>
/// Explicit volatility-microstructure regime classified on each closed bar.
/// </summary>
public enum VolatilityRegime
{
    Warmup = 0,
    OrderlyCompression = 1,
    TrendingExpansion = 2,
    ElevatedNoise = 3,
    JumpShock = 4,
}

/// <summary>
/// Multi-regime breakout strategy driven by Yang-Zhang drift-independent volatility decomposition.
///
/// <para>
/// Enters long on a completed-bar Donchian breakout aligned with the macro EMA and ADX directional
/// conviction, only when the fast/slow Yang-Zhang volatility ratio and inter-bar <c>JumpShare</c>
/// confirm orderly intraday price discovery rather than a gap-driven shock. Sizes positions by
/// ATR stop-risk parity scaled by a Yang-Zhang volatility target, and manages exits with an
/// adaptive chandelier stop that tightens automatically under JumpShock conditions.
/// </para>
/// </summary>
public sealed class VolatilityRegimeBreakoutStrategy : Strategy<VolatilityRegimeBreakoutConfig>
{
    private readonly YangZhangVolatilityEstimator _yzFast;
    private readonly YangZhangVolatilityEstimator _yzSlow;
    private readonly DonchianChannel _donchian;
    private readonly ExponentialMovingAverage _ema;
    private readonly AverageDirectionalIndex _adx;
    private readonly AverageTrueRange _atr;

    private Instrument? _instrument;
    private int _barIndex;
    private int _cooldownUntilBar = -1;
    private decimal _peakEquity;
    private decimal _entryPrice;
    private decimal _initialStopDistance;
    private decimal _activeStopPrice;
    private decimal _highestCloseSinceEntry;
    private bool _exitInFlight;
    private bool _entryInFlight;

    public VolatilityRegimeBreakoutStrategy(VolatilityRegimeBreakoutConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.FastVolPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.SlowVolPeriod, config.FastVolPeriod);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.BreakoutPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.TrendEmaPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.RiskPerTradeFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MaxPositionNotionalFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.StopAtrMultiplier, 0m);

        _yzFast = new YangZhangVolatilityEstimator(config.FastVolPeriod);
        _yzSlow = new YangZhangVolatilityEstimator(config.SlowVolPeriod);
        _donchian = new DonchianChannel(config.BreakoutPeriod, excludeCurrent: true);
        _ema = new ExponentialMovingAverage(config.TrendEmaPeriod);
        _adx = new AverageDirectionalIndex(config.AdxPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
    }

    public VolatilityRegime CurrentRegime { get; private set; } = VolatilityRegime.Warmup;

    public int JumpShockBarsObserved { get; private set; }

    public int EntriesBlockedByShock { get; private set; }

    public int EntriesSubmitted { get; private set; }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found in cache. Strategy will remain idle.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _yzFast);
        RegisterIndicatorForBars(Config.CandleSeries, _yzSlow);
        RegisterIndicatorForBars(Config.CandleSeries, _donchian);
        RegisterIndicatorForBars(Config.CandleSeries, _ema);
        RegisterIndicatorForBars(Config.CandleSeries, _adx);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        _barIndex++;
        decimal close = bar.Close.Value;
        decimal equity = EstimateEquity(close);
        if (equity > _peakEquity)
        {
            _peakEquity = equity;
        }

        if (!IndicatorsReady())
        {
            CurrentRegime = VolatilityRegime.Warmup;
            return;
        }

        decimal volRatio = _yzSlow.Value > 0m ? _yzFast.Value / _yzSlow.Value : 1m;
        decimal jumpShare = _yzFast.JumpShare;
        CurrentRegime = ClassifyRegime(volRatio, jumpShare);
        if (CurrentRegime == VolatilityRegime.JumpShock)
        {
            JumpShockBarsObserved++;
        }

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            ManageOpenLong(bar, CurrentRegime);
            return;
        }

        if (!Portfolio.IsFlat(Config.MarketKey) || _entryInFlight || _exitInFlight)
        {
            return;
        }

        // Drawdown circuit breaker and post-loss cooldown.
        if (_barIndex < _cooldownUntilBar)
        {
            return;
        }

        if (_peakEquity > 0m && (_peakEquity - equity) / _peakEquity >= Config.MaxDrawdownFraction)
        {
            return;
        }

        bool priceBreakout = close > _donchian.Upper && close > _ema.Value;
        bool directionalConviction = _adx.Value >= Config.MinAdx && _adx.PlusDi > _adx.MinusDi;
        if (!priceBreakout || !directionalConviction)
        {
            return;
        }

        if (CurrentRegime is VolatilityRegime.JumpShock or VolatilityRegime.ElevatedNoise)
        {
            if (CurrentRegime == VolatilityRegime.JumpShock)
            {
                EntriesBlockedByShock++;
            }

            return;
        }

        decimal stopDistance = Config.StopAtrMultiplier * _atr.Value;
        if (stopDistance <= 0m)
        {
            return;
        }

        decimal qty = ComputeOrderQuantity(close, equity, stopDistance);
        if (qty <= 0m)
        {
            return;
        }

        _initialStopDistance = stopDistance;
        _entryPrice = close;
        _highestCloseSinceEntry = close;
        _activeStopPrice = close - stopDistance;
        _entryInFlight = true;
        EntriesSubmitted++;

        SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(qty)));
    }

    private void ManageOpenLong(Bar bar, VolatilityRegime regime)
    {
        if (_exitInFlight)
        {
            return;
        }

        decimal close = bar.Close.Value;
        if (close > _highestCloseSinceEntry)
        {
            _highestCloseSinceEntry = close;
        }

        // Once price advances by 1R, lift stop to at least breakeven and engage Chandelier trail.
        if (_initialStopDistance > 0m && _highestCloseSinceEntry >= _entryPrice + _initialStopDistance)
        {
            decimal trailMult = regime == VolatilityRegime.JumpShock
                ? Config.ShockTrailAtrMultiplier
                : Config.TrailAtrMultiplier;
            decimal trailed = Math.Max(_entryPrice, _highestCloseSinceEntry - trailMult * _atr.Value);
            if (trailed > _activeStopPrice)
            {
                _activeStopPrice = trailed;
            }
        }
        else if (regime == VolatilityRegime.JumpShock)
        {
            // Under a sudden gap/jump shock, immediately tighten protection.
            decimal tightened = close - Config.ShockTrailAtrMultiplier * _atr.Value;
            if (tightened > _activeStopPrice)
            {
                _activeStopPrice = tightened;
            }
        }

        bool hitStop = bar.Low.Value <= _activeStopPrice || close <= _activeStopPrice;
        bool trendBroken = close < _ema.Value && _adx.MinusDi > _adx.PlusDi;
        bool shockBelowTrend = regime == VolatilityRegime.JumpShock && close < _ema.Value;

        if (hitStop || trendBroken || shockBelowTrend)
        {
            if (close < _entryPrice)
            {
                _cooldownUntilBar = _barIndex + Config.CooldownBars;
            }

            _exitInFlight = true;
            CloseAllPositions(Config.MarketKey);
        }
    }

    private decimal ComputeOrderQuantity(decimal price, decimal equity, decimal stopDistance)
    {
        if (_instrument is null || price <= 0m || equity <= 0m)
        {
            return 0m;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        decimal freeQuote = account?.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? equity;
        if (freeQuote <= 0m)
        {
            return 0m;
        }

        // Risk-parity sizing with Yang-Zhang volatility targeting factor.
        decimal volScale = _yzFast.Value > Config.TargetBarVolatility && _yzFast.Value > 0m
            ? Config.TargetBarVolatility / _yzFast.Value
            : 1m;
        decimal riskBudget = equity * Config.RiskPerTradeFraction * volScale;
        decimal qtyByRisk = riskBudget / stopDistance;

        // Leave fee headroom when capping against free quote balance.
        decimal maxNotional = Math.Min(equity * Config.MaxPositionNotionalFraction, freeQuote * 0.98m);
        decimal qtyByCap = maxNotional / price;

        decimal rawQty = Math.Min(qtyByRisk, qtyByCap);
        decimal step = _instrument.SizeIncrement.Value;
        decimal rounded = step > 0m ? Math.Floor(rawQty / step) * step : rawQty;
        decimal minQty = _instrument.MinQuantity?.Value ?? step;
        return rounded >= minQty ? rounded : 0m;
    }

    private decimal EstimateEquity(decimal markPrice)
    {
        if (_instrument is null)
        {
            return 0m;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        if (account is null)
        {
            return 0m;
        }

        decimal quoteTotal = account.BalanceTotal(_instrument.QuoteCurrency)?.Amount ?? 0m;
        decimal basePos = Portfolio.NetPosition(Config.MarketKey);
        return quoteTotal + basePos * markPrice;
    }

    private VolatilityRegime ClassifyRegime(decimal volRatio, decimal jumpShare)
    {
        if (volRatio > Config.ShockVolRatio || jumpShare > Config.ShockJumpShare)
        {
            return VolatilityRegime.JumpShock;
        }

        if (volRatio > Config.MaxEntryVolRatio || jumpShare > Config.MaxEntryJumpShare)
        {
            return VolatilityRegime.ElevatedNoise;
        }

        return volRatio < 0.85m ? VolatilityRegime.OrderlyCompression : VolatilityRegime.TrendingExpansion;
    }

    private bool IndicatorsReady() =>
        _yzFast.IsInitialized &&
        _yzSlow.IsInitialized &&
        _donchian.IsInitialized &&
        _ema.IsInitialized &&
        _adx.IsInitialized &&
        _atr.IsInitialized;

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.OrderSide == OrderSide.Buy)
        {
            _entryInFlight = false;
            _entryPrice = e.LastPx.Value;
            _highestCloseSinceEntry = e.LastPx.Value;
            if (_initialStopDistance > 0m)
            {
                _activeStopPrice = _entryPrice - _initialStopDistance;
            }
        }
        else
        {
            _exitInFlight = false;
            _entryPrice = 0m;
            _activeStopPrice = 0m;
            _initialStopDistance = 0m;
            _highestCloseSinceEntry = 0m;
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        _entryInFlight = false;
        _exitInFlight = false;
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        _entryInFlight = false;
        _exitInFlight = false;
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
