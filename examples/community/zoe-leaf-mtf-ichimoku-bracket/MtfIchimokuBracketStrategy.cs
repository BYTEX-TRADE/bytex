using System.Globalization;
using System.Text;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace ZoeLeaf.MtfIchimokuBracket;

/// <summary>
/// Long-only multi-timeframe strategy pairing a deterministic higher-timeframe (HTF) <see cref="Ichimoku"/> cloud
/// regime filter with lower-timeframe (LTF) <see cref="Stochastics"/> pullback entries and native atomic
/// <see cref="OrderFactory.BracketOrder"/> execution (OTO market entry linked to OUO stop-loss and take-profit).
/// </summary>
public sealed class MtfIchimokuBracketStrategy : Strategy<MtfIchimokuBracketConfig>
{
    private const string StateKey = "mtf_ichimoku_bracket_state_v1";
    private const long NanosPerMinute = 60_000_000_000L;

    private readonly Ichimoku _htfIchimoku;
    private readonly AverageTrueRange _htfAtr;
    private readonly Stochastics _ltfStoch;
    private readonly long _htfIntervalNanos;

    private readonly CandleSeries _htfCandleSeries;
    private Instrument? _instrument;

    // Deterministic HTF bucket accumulator
    private bool _hasBucket;
    private long _bucketIndex;
    private decimal _bucketOpen;
    private decimal _bucketHigh;
    private decimal _bucketLow;
    private decimal _bucketClose;
    private decimal _bucketVolume;
    private decimal _lastHtfClose;
    private bool _hasClosedHtfBar;

    // Prior-bar LTF Stochastics state for clean crossover detection
    private bool _hasPrevStoch;
    private decimal _prevStochK;
    private decimal _prevStochD;

    // Active bracket and cooldown tracking
    private ClientOrderId? _entryOrderId;
    private ClientOrderId? _stopOrderId;
    private ClientOrderId? _takeProfitOrderId;
    private bool _exitInFlight;
    private int _cooldownRemaining;

    public MtfIchimokuBracketStrategy(MtfIchimokuBracketConfig config)
        : base(config)
    {
        ValidateConfig(config);
        _htfIntervalNanos = config.HtfMinutes * NanosPerMinute;
        _htfIchimoku = new Ichimoku(
            config.IchimokuConversionPeriod,
            config.IchimokuBasePeriod,
            config.IchimokuSpanBPeriod,
            config.IchimokuDisplacement);
        _htfAtr = new AverageTrueRange(config.HtfAtrPeriod);
        _ltfStoch = new Stochastics(config.StochKPeriod, config.StochDPeriod);
        _htfCandleSeries = new CandleSeries(
            config.MarketKey,
            new SamplingRule(config.HtfMinutes, SamplingMethod.Minute, PriceType.Last),
            CandleOrigin.Computed);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found; stopping strategy", Config.MarketKey);
            Stop();
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _ltfStoch);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _htfIchimoku.Reset();
        _htfAtr.Reset();
        _ltfStoch.Reset();
        _hasBucket = false;
        _bucketIndex = 0;
        _bucketOpen = 0m;
        _bucketHigh = 0m;
        _bucketLow = 0m;
        _bucketClose = 0m;
        _bucketVolume = 0m;
        _lastHtfClose = 0m;
        _hasClosedHtfBar = false;
        _hasPrevStoch = false;
        _prevStochK = 0m;
        _prevStochD = 0m;
        ResetActiveOrderState();
        _cooldownRemaining = 0;
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        bool closedNewHtfBar = AccumulateHigherTimeframeBar(bar);

        decimal prevK = _prevStochK;
        decimal prevD = _prevStochD;
        bool hadPrevStoch = _hasPrevStoch;
        if (_ltfStoch.IsInitialized)
        {
            _prevStochK = _ltfStoch.ValueK;
            _prevStochD = _ltfStoch.ValueD;
            _hasPrevStoch = true;
        }

        if (!_htfIchimoku.IsInitialized || !_htfAtr.IsInitialized || !_ltfStoch.IsInitialized || !hadPrevStoch || !_hasClosedHtfBar)
        {
            return;
        }

        if (_cooldownRemaining > 0 && Portfolio.IsFlat(Config.MarketKey) && _entryOrderId is null)
        {
            _cooldownRemaining--;
        }

        if (_entryOrderId is not null || _exitInFlight)
        {
            return;
        }

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            // Structural macro invalidation: if a closed HTF candle breaks below the Kumo cloud bottom, exit cleanly.
            if (closedNewHtfBar && _lastHtfClose < _htfIchimoku.CloudBottom)
            {
                _exitInFlight = true;
                CancelAllOrders(Config.MarketKey);
                CloseAllPositions(Config.MarketKey, tags: ["HTF_CLOUD_BREAK"]);
            }

            return;
        }

        if (!Portfolio.IsFlat(Config.MarketKey) || _cooldownRemaining > 0)
        {
            return;
        }

        TrySubmitBracketEntry(bar, prevK, prevD);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        if (_entryOrderId is { } entryId && e.ClientOrderId == entryId)
        {
            Order? entry = Cache.Order(entryId);
            if (entry is not { IsOpen: true })
            {
                _entryOrderId = null;
            }
        }
        else if (_stopOrderId is { } stopId && e.ClientOrderId == stopId)
        {
            Order? stop = Cache.Order(stopId);
            if (stop is not { IsOpen: true })
            {
                _stopOrderId = null;
            }
        }
        else if (_takeProfitOrderId is { } tpId && e.ClientOrderId == tpId)
        {
            Order? tp = Cache.Order(tpId);
            if (tp is not { IsOpen: true })
            {
                _takeProfitOrderId = null;
            }
        }
    }

    protected override void OnOrderRejected(OrderRejected e) => ClearOrderReference(e.ClientOrderId);

    protected override void OnOrderDenied(OrderDenied e) => ClearOrderReference(e.ClientOrderId);

    protected override void OnOrderCanceled(OrderCanceled e) => ClearOrderReference(e.ClientOrderId);

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        _cooldownRemaining = e.RealizedPnl.Amount < 0m
            ? Math.Max(Config.BaseCooldownBars, Config.LossCooldownBars)
            : Config.BaseCooldownBars;
        ResetActiveOrderState();
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        PersistedState state = new(
            HasBucket: _hasBucket,
            BucketIndex: _bucketIndex,
            BucketOpen: _bucketOpen.ToString(CultureInfo.InvariantCulture),
            BucketHigh: _bucketHigh.ToString(CultureInfo.InvariantCulture),
            BucketLow: _bucketLow.ToString(CultureInfo.InvariantCulture),
            BucketClose: _bucketClose.ToString(CultureInfo.InvariantCulture),
            BucketVolume: _bucketVolume.ToString(CultureInfo.InvariantCulture),
            LastHtfClose: _lastHtfClose.ToString(CultureInfo.InvariantCulture),
            HasClosedHtfBar: _hasClosedHtfBar,
            HasPrevStoch: _hasPrevStoch,
            PrevStochK: _prevStochK.ToString(CultureInfo.InvariantCulture),
            PrevStochD: _prevStochD.ToString(CultureInfo.InvariantCulture),
            EntryOrderId: _entryOrderId?.Value,
            StopOrderId: _stopOrderId?.Value,
            TakeProfitOrderId: _takeProfitOrderId?.Value,
            ExitInFlight: _exitInFlight,
            CooldownRemaining: _cooldownRemaining);

        return new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [StateKey] = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(state)),
        };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.TryGetValue(StateKey, out byte[]? payload) || payload is null || payload.Length == 0)
        {
            return;
        }

        PersistedState? restored = JsonSerializer.Deserialize<PersistedState>(Encoding.UTF8.GetString(payload));
        if (restored is null)
        {
            return;
        }

        _hasBucket = restored.HasBucket;
        _bucketIndex = restored.BucketIndex;
        _bucketOpen = ParseDecimal(restored.BucketOpen);
        _bucketHigh = ParseDecimal(restored.BucketHigh);
        _bucketLow = ParseDecimal(restored.BucketLow);
        _bucketClose = ParseDecimal(restored.BucketClose);
        _bucketVolume = ParseDecimal(restored.BucketVolume);
        _lastHtfClose = ParseDecimal(restored.LastHtfClose);
        _hasClosedHtfBar = restored.HasClosedHtfBar;
        _hasPrevStoch = restored.HasPrevStoch;
        _prevStochK = ParseDecimal(restored.PrevStochK);
        _prevStochD = ParseDecimal(restored.PrevStochD);
        _entryOrderId = string.IsNullOrEmpty(restored.EntryOrderId) ? null : new ClientOrderId(restored.EntryOrderId);
        _stopOrderId = string.IsNullOrEmpty(restored.StopOrderId) ? null : new ClientOrderId(restored.StopOrderId);
        _takeProfitOrderId = string.IsNullOrEmpty(restored.TakeProfitOrderId) ? null : new ClientOrderId(restored.TakeProfitOrderId);
        _exitInFlight = restored.ExitInFlight;
        _cooldownRemaining = restored.CooldownRemaining;
    }

    private bool AccumulateHigherTimeframeBar(Bar ltfBar)
    {
        long ltfInterval = ltfBar.CandleSeries.Spec.IntervalNanos;
        long openTime = ltfBar.EventTime.Value - ltfInterval;
        long bucket = openTime / _htfIntervalNanos;
        bool emitted = false;

        if (_hasBucket && bucket != _bucketIndex)
        {
            EmitClosedHtfBar(new UnixNanos((_bucketIndex + 1) * _htfIntervalNanos));
            _hasBucket = false;
            emitted = true;
        }

        if (!_hasBucket)
        {
            _hasBucket = true;
            _bucketIndex = bucket;
            _bucketOpen = ltfBar.Open.Value;
            _bucketHigh = ltfBar.High.Value;
            _bucketLow = ltfBar.Low.Value;
            _bucketClose = ltfBar.Close.Value;
            _bucketVolume = ltfBar.Volume.Value;
        }
        else
        {
            _bucketHigh = Math.Max(_bucketHigh, ltfBar.High.Value);
            _bucketLow = Math.Min(_bucketLow, ltfBar.Low.Value);
            _bucketClose = ltfBar.Close.Value;
            _bucketVolume += ltfBar.Volume.Value;
        }

        // If this LTF bar finishes exactly on the HTF boundary, close and emit the HTF bar immediately without 1-bar lag.
        if (ltfBar.EventTime.Value >= (_bucketIndex + 1) * _htfIntervalNanos)
        {
            EmitClosedHtfBar(ltfBar.EventTime);
            _hasBucket = false;
            emitted = true;
        }

        return emitted;
    }

    private void EmitClosedHtfBar(UnixNanos closeTime)
    {
        Bar htfBar = new(
            _htfCandleSeries,
            _instrument!.MakePrice(_bucketOpen),
            _instrument.MakePrice(_bucketHigh),
            _instrument.MakePrice(_bucketLow),
            _instrument.MakePrice(_bucketClose),
            _instrument.MakeQuantity(_bucketVolume),
            closeTime,
            closeTime);

        _htfIchimoku.Update(htfBar);
        _htfAtr.Update(htfBar);
        _lastHtfClose = _bucketClose;
        _hasClosedHtfBar = true;
    }

    private void TrySubmitBracketEntry(Bar bar, decimal prevStochK, decimal prevStochD)
    {
        decimal close = bar.Close.Value;
        decimal htfAtr = _htfAtr.Value;
        if (close <= 0m || htfAtr <= 0m)
        {
            return;
        }

        // 1. Higher-timeframe Ichimoku bullish regime gate
        bool htfBullishRegime = _lastHtfClose > _htfIchimoku.CloudTop
            && _htfIchimoku.CloudIsBullish
            && _htfIchimoku.ConversionLine >= _htfIchimoku.BaseLine
            && _lastHtfClose > _htfIchimoku.ChikouReference
            && close > _htfIchimoku.CloudTop;

        if (!htfBullishRegime)
        {
            return;
        }

        // 2. Lower-timeframe Stochastics oversold pullback cross-up trigger
        bool stochPullbackCross = prevStochK <= Config.StochOversold
            && prevStochK <= prevStochD
            && _ltfStoch.ValueK > _ltfStoch.ValueD
            && _ltfStoch.ValueK > prevStochK
            && close > bar.Open.Value;

        if (!stochPullbackCross)
        {
            return;
        }

        // 3. Structural stop anchored near HTF Kijun-sen, bounded to [MinStopHtfAtr, MaxStopHtfAtr]
        decimal minStopDist = Config.MinStopHtfAtrMultiple * htfAtr;
        decimal maxStopDist = Config.MaxStopHtfAtrMultiple * htfAtr;
        decimal kijunDist = close > _htfIchimoku.BaseLine ? (close - _htfIchimoku.BaseLine) + (0.25m * htfAtr) : minStopDist;
        decimal stopDistance = Math.Clamp(kijunDist, minStopDist, maxStopDist);
        decimal targetDistance = stopDistance * Config.RewardToRisk;

        decimal roundTripFee = Math.Max(0m, _instrument!.TakerFee + _instrument.MakerFee);
        if (roundTripFee > 0m && Config.MinRewardToFeeMultiple > 0m
            && (targetDistance / close) < (roundTripFee * Config.MinRewardToFeeMultiple))
        {
            return;
        }

        Quantity? quantity = CalculateOrderQuantity(close, stopDistance);
        if (quantity is null)
        {
            return;
        }

        decimal tick = _instrument.PriceIncrement.Value;
        Price stopPrice = RoundDownPrice(Math.Min(close - stopDistance, close - (tick * 2m)));
        Price takeProfitPrice = RoundUpPrice(Math.Max(close + targetDistance, close + (tick * 2m)));

        Log.LogInformation(
            "Submitting MTF bracket Buy {Qty} @ ~{Close} (SL={Stop}, TP={TakeProfit}, HTF_ATR={HtfAtr}, StochK={StochK})",
            quantity.Value,
            bar.Close,
            stopPrice,
            takeProfitPrice,
            htfAtr.ToString("F2", CultureInfo.InvariantCulture),
            _ltfStoch.ValueK.ToString("F1", CultureInfo.InvariantCulture));

        OrderList bracket = OrderFactory.BracketOrder(
            Config.MarketKey,
            OrderSide.Buy,
            quantity.Value,
            stopPrice,
            takeProfitPrice,
            entryType: OrderType.Market,
            stopLossType: OrderType.StopMarket,
            takeProfitType: OrderType.Limit,
            takeProfitPostOnly: false,
            entryTags: ["MTF_ENTRY"],
            stopLossTags: ["MTF_STOP"],
            takeProfitTags: ["MTF_TP"]);

        _entryOrderId = bracket.Orders[0].ClientOrderId;
        _stopOrderId = bracket.Orders[1].ClientOrderId;
        _takeProfitOrderId = bracket.Orders[2].ClientOrderId;
        SubmitOrderList(bracket);
    }

    private void ClearOrderReference(ClientOrderId orderId)
    {
        if (_entryOrderId == orderId)
        {
            _entryOrderId = null;
        }
        else if (_stopOrderId == orderId)
        {
            _stopOrderId = null;
        }
        else if (_takeProfitOrderId == orderId)
        {
            _takeProfitOrderId = null;
        }
        else if (_exitInFlight)
        {
            _exitInFlight = false;
        }
    }

    private void ResetActiveOrderState()
    {
        _entryOrderId = null;
        _stopOrderId = null;
        _takeProfitOrderId = null;
        _exitInFlight = false;
    }

    private Quantity? CalculateOrderQuantity(decimal closePrice, decimal stopDistance)
    {
        if (_instrument is null || closePrice <= 0m || stopDistance <= 0m)
        {
            return null;
        }

        decimal freeQuote = Portfolio.Account(Config.MarketKey.Venue)?.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? 0m;
        if (freeQuote <= 0m)
        {
            return null;
        }

        decimal riskBudget = freeQuote * Config.RiskPerTradeFraction;
        decimal riskSizedQty = riskBudget / stopDistance;
        decimal notionalCappedQty = (freeQuote * Config.MaxQuoteFraction) / closePrice;
        decimal rawQty = Math.Min(Config.MaxOrderQuantity, Math.Min(riskSizedQty, notionalCappedQty));

        decimal flooredQty = FloorToIncrement(rawQty, _instrument.SizeIncrement.Value);
        decimal minQty = _instrument.MinQuantity?.Value ?? _instrument.SizeIncrement.Value;
        return flooredQty < minQty ? null : _instrument.MakeQuantity(flooredQty);
    }

    private Price RoundDownPrice(decimal raw)
    {
        decimal increment = _instrument!.PriceIncrement.Value;
        decimal rounded = FloorToIncrement(raw, increment);
        return _instrument.MakePrice(Math.Max(increment, rounded));
    }

    private Price RoundUpPrice(decimal raw)
    {
        decimal increment = _instrument!.PriceIncrement.Value;
        decimal rounded = Math.Ceiling(raw / increment) * increment;
        return _instrument.MakePrice(Math.Max(increment, rounded));
    }

    private static decimal FloorToIncrement(decimal value, decimal increment) =>
        increment <= 0m ? value : Math.Floor(value / increment) * increment;

    private static decimal ParseDecimal(string? text) =>
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal value) ? value : 0m;

    private static void ValidateConfig(MtfIchimokuBracketConfig config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.HtfMinutes, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.IchimokuConversionPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.IchimokuBasePeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.IchimokuSpanBPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.IchimokuDisplacement, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.HtfAtrPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.StochKPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.StochDPeriod, 1);

        if (config.MinStopHtfAtrMultiple <= 0m || config.MaxStopHtfAtrMultiple < config.MinStopHtfAtrMultiple)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Expected 0 < MinStopHtfAtrMultiple <= MaxStopHtfAtrMultiple.");
        }

        if (config.RewardToRisk <= 0m || config.RiskPerTradeFraction <= 0m || config.RiskPerTradeFraction > 0.25m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "RewardToRisk must be > 0 and RiskPerTradeFraction in (0, 0.25].");
        }
    }

    private sealed record PersistedState(
        bool HasBucket,
        long BucketIndex,
        string BucketOpen,
        string BucketHigh,
        string BucketLow,
        string BucketClose,
        string BucketVolume,
        string LastHtfClose,
        bool HasClosedHtfBar,
        bool HasPrevStoch,
        string PrevStochK,
        string PrevStochD,
        string? EntryOrderId,
        string? StopOrderId,
        string? TakeProfitOrderId,
        bool ExitInFlight,
        int CooldownRemaining);
}
