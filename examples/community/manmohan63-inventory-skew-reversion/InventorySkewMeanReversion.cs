using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.Manmohan63;

/// <summary>
/// Configuration for <see cref="InventorySkewMeanReversion"/>.
/// All price, volatility, sizing and risk parameters use exact <see cref="decimal"/> arithmetic.
/// </summary>
public sealed record InventorySkewMeanReversionConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Lookback window for Bollinger fair-value anchor and realized standard deviation.</summary>
    public int FairValuePeriod { get; init; } = 60;

    /// <summary>Bollinger band width multiplier used to extract realized standard deviation.</summary>
    public decimal BollingerMultiplier { get; init; } = 2.0m;

    /// <summary>ATR window for range-volatility scaling and stop distance.</summary>
    public int AtrPeriod { get; init; } = 24;

    /// <summary>Rolling bar window for volume-weighted order-flow closing pressure.</summary>
    public int FlowPressurePeriod { get; init; } = 14;

    /// <summary>Slow trend anchor EMA period used to guard against counter-trend adverse selection.</summary>
    public int TrendEmaPeriod { get; init; } = 180;

    /// <summary>Avellaneda-Stoikov inventory risk-aversion coefficient (gamma).</summary>
    public decimal RiskAversionGamma { get; init; } = 0.35m;

    /// <summary>Base entry distance in standard deviations from the skewed reservation price.</summary>
    public decimal EntrySigmaMultiple { get; init; } = 1.75m;

    /// <summary>Additional spread buffer proportional to ATR to cover fees and slippage.</summary>
    public decimal AtrSpreadFactor { get; init; } = 0.50m;

    /// <summary>Minimum expected reversion edge as a fraction of price (e.g. 0.005 = 50 bps) to clear round-trip fees.</summary>
    public decimal MinEdgeFraction { get; init; } = 0.0050m;

    /// <summary>Target exit cushion above reservation price in sigma units for a 1-lot position (reduced by inventory skew).</summary>
    public decimal ExitCushionSigma { get; init; } = 0.75m;

    /// <summary>Fair-value tick skew per unit of rolling order-flow pressure in ATR units.</summary>
    public decimal FlowSkewSensitivity { get; init; } = 0.40m;

    /// <summary>Absolute order-flow pressure above which toxic-flow retreat widens the vulnerable side.</summary>
    public decimal ToxicFlowThreshold { get; init; } = 0.45m;

    /// <summary>Extra ATR widening applied on the vulnerable side during toxic flow bursts.</summary>
    public decimal ToxicFlowWidenAtr { get; init; } = 2.00m;

    /// <summary>Maximum base trade lot size (in base asset units, e.g., BTC).</summary>
    public decimal BaseTradeSize { get; init; } = 0.50m;

    /// <summary>Minimum volatility-scaled lot size when ATR is elevated.</summary>
    public decimal MinTradeSize { get; init; } = 0.10m;

    /// <summary>Target per-bar ATR percentage (e.g. 0.0015 = 15 bps) for inverse-volatility sizing.</summary>
    public decimal TargetAtrPct { get; init; } = 0.0015m;

    /// <summary>Maximum cumulative inventory cap expressed in multiples of <see cref="BaseTradeSize"/>.</summary>
    public decimal MaxInventoryLots { get; init; } = 3.0m;

    /// <summary>Minimum bars between consecutive scale-in additions.</summary>
    public int ScaleInCooldownBars { get; init; } = 15;

    /// <summary>Hard protective stop-loss distance from average entry in ATR multiples.</summary>
    public decimal StopAtrMultiple { get; init; } = 10.0m;

    /// <summary>Maximum bar holding duration before flattening an un-reverted position.</summary>
    public int MaxHoldBars { get; init; } = 360;

    /// <summary>Realized + unrealized drawdown cap in quote currency that triggers protective cooldown.</summary>
    public decimal MaxDrawdownQuote { get; init; } = 25_000m;

    /// <summary>Number of bars to pause new entries after a drawdown brake or stop-out.</summary>
    public int CooldownBars { get; init; } = 30;

    /// <summary>Allow shorting when price is below the slow trend EMA.</summary>
    public bool AllowShort { get; init; } = true;
}

/// <summary>
/// Volatility-scaled mean-reversion strategy inspired by Avellaneda-Stoikov (2008)
/// inventory-skew optimal quoting and order-flow toxicity retreat.
///
/// <para>
/// On each closed bar:
/// 1. Computes realized standard deviation sigma from Bollinger Bands, range volatility from ATR,
///    and macro drift direction from a slow EMA.
/// 2. Computes rolling volume-weighted closing pressure in [-1, 1] as an order-flow toxicity proxy.
/// 3. Computes the inventory-skewed reservation price
///    <c>r = mid + FlowSkewSensitivity * pressure * ATR - qLots * gamma * sigma</c>.
/// 4. Enforces a fee-aware minimum edge gate (<see cref="InventorySkewMeanReversionConfig.MinEdgeFraction"/>),
///    scales lot size inversely with realized ATR%, caps cumulative inventory at
///    <c>MaxInventoryLots</c>, retreats from extreme one-sided toxic flow, and enforces
///    an ATR hard stop, time stop, and peak-to-trough drawdown circuit breaker.
/// </para>
/// </summary>
public sealed class InventorySkewMeanReversion : Strategy<InventorySkewMeanReversionConfig>
{
    private readonly BollingerBands _bands;
    private readonly AverageTrueRange _atr;
    private readonly ExponentialMovingAverage _trendEma;
    private readonly RollingWindow _signedVolume;
    private readonly RollingWindow _volume;

    private Instrument? _instrument;
    private decimal _entryReferencePrice;
    private decimal _peakStrategyPnl;
    private int _barsInPosition;
    private int _barsSinceLastEntry;
    private int _cooldownRemaining;

    public InventorySkewMeanReversion(InventorySkewMeanReversionConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.FairValuePeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.BollingerMultiplier, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.AtrPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.FlowPressurePeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.TrendEmaPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.BaseTradeSize, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MinTradeSize, 0m);

        _bands = new BollingerBands(config.FairValuePeriod, config.BollingerMultiplier);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _trendEma = new ExponentialMovingAverage(config.TrendEmaPeriod);
        _signedVolume = new RollingWindow(config.FlowPressurePeriod);
        _volume = new RollingWindow(config.FlowPressurePeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found in cache. Strategy will remain idle.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _bands);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _trendEma);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        decimal flowPressure = UpdateFlowPressure(bar);

        if (!_bands.IsInitialized || !_atr.IsInitialized || !_trendEma.IsInitialized || !_volume.IsFull)
        {
            return;
        }

        decimal close = bar.Close.Value;
        decimal atr = _atr.Value;
        if (close <= 0m || atr <= 0m)
        {
            return;
        }

        _barsSinceLastEntry++;

        // 1. Portfolio state & strategy-level peak-to-trough drawdown brake
        decimal netPosition = Portfolio.NetPosition(Config.MarketKey);
        bool isFlat = Portfolio.IsFlat(Config.MarketKey);

        Money? totalPnl = Portfolio.TotalPnl(Config.MarketKey);
        if (totalPnl is { Amount: decimal currentPnl })
        {
            if (currentPnl > _peakStrategyPnl)
            {
                _peakStrategyPnl = currentPnl;
            }

            if (_peakStrategyPnl - currentPnl >= Config.MaxDrawdownQuote)
            {
                if (!isFlat)
                {
                    Log.LogWarning("Drawdown brake tripped (DD >= {MaxDd}). Flattening position at {Close}.", Config.MaxDrawdownQuote, close);
                    FlattenPosition();
                }

                _cooldownRemaining = Config.CooldownBars;
                _peakStrategyPnl = currentPnl;
                return;
            }
        }

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
            return;
        }

        // 2. Realized volatility sigma and Avellaneda-Stoikov skewed reservation price
        decimal sigma = (_bands.Upper - _bands.Lower) / (2m * Config.BollingerMultiplier);
        if (sigma <= 0m)
        {
            return;
        }

        decimal qLots = netPosition / Config.BaseTradeSize;
        decimal fairAnchor = _bands.Middle + (Config.FlowSkewSensitivity * flowPressure * atr);
        decimal reservationPrice = fairAnchor - (qLots * Config.RiskAversionGamma * sigma);

        // 3. Manage open inventory: inventory-skewed exit target, ATR hard stop, time stop
        if (!isFlat)
        {
            _barsInPosition++;
            bool isLong = netPosition > 0m;
            decimal stopDistance = Config.StopAtrMultiple * atr;

            bool stopHit = isLong
                ? close <= _entryReferencePrice - stopDistance
                : close >= _entryReferencePrice + stopDistance;

            // Single-lot positions aim for ExitCushionSigma beyond fair value; larger inventory
            // shifts reservationPrice aggressively inward to realize gains and shed risk earlier.
            decimal longExitTarget = Math.Max(
                reservationPrice + (Config.ExitCushionSigma * sigma),
                _entryReferencePrice * (1m + Config.MinEdgeFraction));
            decimal shortExitTarget = Math.Min(
                reservationPrice - (Config.ExitCushionSigma * sigma),
                _entryReferencePrice * (1m - Config.MinEdgeFraction));

            bool revertedToTarget = isLong
                ? close >= longExitTarget
                : close <= shortExitTarget;

            bool timedOut = _barsInPosition >= Config.MaxHoldBars;

            if (stopHit)
            {
                FlattenPosition();
                _cooldownRemaining = Config.CooldownBars;
                return;
            }

            if (revertedToTarget || timedOut)
            {
                FlattenPosition();
                return;
            }
        }
        else
        {
            _barsInPosition = 0;
        }

        if (!isFlat && _barsSinceLastEntry < Config.ScaleInCooldownBars)
        {
            return;
        }

        // 4. Volatility-scaled entry band + fee floor + asymmetric toxic-flow retreat
        decimal feeFloor = close * Config.MinEdgeFraction;
        decimal baseBand = Math.Max((Config.EntrySigmaMultiple * sigma) + (Config.AtrSpreadFactor * atr), feeFloor);

        decimal longToxicityPad = 0m;
        decimal shortToxicityPad = 0m;
        decimal absPressure = Math.Abs(flowPressure);
        if (absPressure > Config.ToxicFlowThreshold && Config.ToxicFlowThreshold < 1m)
        {
            decimal excess = (absPressure - Config.ToxicFlowThreshold) / (1m - Config.ToxicFlowThreshold);
            if (flowPressure < 0m)
            {
                longToxicityPad = Config.ToxicFlowWidenAtr * excess * atr;
            }
            else
            {
                shortToxicityPad = Config.ToxicFlowWidenAtr * excess * atr;
            }
        }

        decimal longTrigger = reservationPrice - baseBand - longToxicityPad;
        decimal shortTrigger = reservationPrice + baseBand + shortToxicityPad;
        decimal maxInventoryQty = Config.MaxInventoryLots * Config.BaseTradeSize;

        // Regime alignment: fade pullbacks in the direction of the slow trend anchor
        bool macroBullish = _bands.Middle >= _trendEma.Value;

        // 5. Inverse-volatility lot sizing clamped to [MinTradeSize, BaseTradeSize]
        decimal atrPct = atr / close;
        decimal volScalar = atrPct > 0m ? Config.TargetAtrPct / atrPct : 1m;
        decimal scaledSize = Math.Clamp(Config.BaseTradeSize * volScalar, Config.MinTradeSize, Config.BaseTradeSize);

        if (macroBullish && close <= longTrigger && netPosition + scaledSize <= maxInventoryQty)
        {
            Quantity qty = _instrument.MakeQuantity(scaledSize);
            if (qty.Value > 0m)
            {
                SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, qty));
                _barsSinceLastEntry = 0;
            }
        }
        else if (Config.AllowShort && !macroBullish && close >= shortTrigger && netPosition - scaledSize >= -maxInventoryQty)
        {
            Quantity qty = _instrument.MakeQuantity(scaledSize);
            if (qty.Value > 0m)
            {
                SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Sell, qty));
                _barsSinceLastEntry = 0;
            }
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (Portfolio.IsFlat(Config.MarketKey))
        {
            _entryReferencePrice = 0m;
            _barsInPosition = 0;
        }
        else if (_entryReferencePrice == 0m)
        {
            _entryReferencePrice = e.LastPx.Value;
        }
        else
        {
            // Smooth reference anchor when scaling into an existing position
            _entryReferencePrice = (_entryReferencePrice + e.LastPx.Value) / 2m;
        }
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

    private void FlattenPosition()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
        _entryReferencePrice = 0m;
        _barsInPosition = 0;
    }

    private decimal UpdateFlowPressure(Bar bar)
    {
        decimal range = bar.High.Value - bar.Low.Value;
        decimal volume = bar.Volume.Value;
        decimal signedVolume = 0m;

        if (range != 0m && volume != 0m)
        {
            decimal numerator = 2m * bar.Close.Value - bar.High.Value - bar.Low.Value;
            signedVolume = (numerator * volume) / range;
        }

        _signedVolume.Add(signedVolume);
        _volume.Add(volume);

        if (!_volume.IsFull)
        {
            return 0m;
        }

        decimal totalSigned = 0m;
        decimal totalVol = 0m;
        for (int i = 0; i < _volume.Count; i++)
        {
            totalSigned += _signedVolume[i];
            totalVol += _volume[i];
        }

        return totalVol == 0m ? 0m : totalSigned / totalVol;
    }
}
