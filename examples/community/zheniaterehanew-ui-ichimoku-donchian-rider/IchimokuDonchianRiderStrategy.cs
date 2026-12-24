using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.IchimokuDonchianRider;

public sealed record IchimokuDonchianRiderConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int ConversionPeriod { get; init; } = 9;

    public int BasePeriod { get; init; } = 26;

    public int SpanBPeriod { get; init; } = 52;

    public int DonchianEntryPeriod { get; init; } = 20;

    public int DonchianExitPeriod { get; init; } = 10;

    public int AtrPeriod { get; init; } = 14;

    public decimal TargetAtrDollarRisk { get; init; } = 150m;

    public decimal MinPositionQty { get; init; } = 0.05m;

    public decimal MaxPositionQty { get; init; } = 1.0m;

    public int MinHoldBars { get; init; } = 8;
}

/// <summary>
/// Long-only trend-following strategy using Ichimoku's displaced current-bar cloud
/// (<c>CloudTop</c>, <c>CloudBottom</c>, <c>CloudIsBullish</c>) paired with
/// <c>DonchianChannel(excludeCurrent: true)</c> asymmetric breakout/exit channels
/// and pure-decimal inverse-ATR volatility sizing.
/// </summary>
public sealed class IchimokuDonchianRiderStrategy : Strategy<IchimokuDonchianRiderConfig>
{
    private readonly Ichimoku _ichimoku;
    private readonly DonchianChannel _entryChannel;
    private readonly DonchianChannel _exitChannel;
    private readonly AverageTrueRange _atr;

    private Instrument? _instrument;
    private int _barsHeld;

    public IchimokuDonchianRiderStrategy(IchimokuDonchianRiderConfig config)
        : base(config)
    {
        _ichimoku = new Ichimoku(config.ConversionPeriod, config.BasePeriod, config.SpanBPeriod);
        _entryChannel = new DonchianChannel(config.DonchianEntryPeriod, excludeCurrent: true);
        _exitChannel = new DonchianChannel(config.DonchianExitPeriod, excludeCurrent: true);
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

        RegisterIndicatorForBars(Config.CandleSeries, _ichimoku);
        RegisterIndicatorForBars(Config.CandleSeries, _entryChannel);
        RegisterIndicatorForBars(Config.CandleSeries, _exitChannel);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || !_ichimoku.IsInitialized || !_entryChannel.IsInitialized || !_exitChannel.IsInitialized || !_atr.IsInitialized)
        {
            return;
        }

        decimal close = bar.Close.Value;
        decimal atr = _atr.Value;
        if (close <= 0m || atr <= 0m)
        {
            return;
        }

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            _barsHeld++;
            bool cloudBreakdown = close < _ichimoku.CloudBottom;
            bool channelBreakdown = _barsHeld >= Config.MinHoldBars && close < _exitChannel.Lower;
            bool kijunCrossDown = _barsHeld >= Config.MinHoldBars &&
                                  _ichimoku.ConversionLine < _ichimoku.BaseLine &&
                                  close < _ichimoku.BaseLine;

            if (cloudBreakdown || channelBreakdown || kijunCrossDown)
            {
                CloseAllPositions(Config.MarketKey);
                _barsHeld = 0;
            }

            return;
        }

        bool aboveBullishCloud = _ichimoku.CloudIsBullish && close > _ichimoku.CloudTop;
        bool tkBullish = _ichimoku.ConversionLine > _ichimoku.BaseLine;
        bool donchianBreakout = close > _entryChannel.Upper;

        if (aboveBullishCloud && tkBullish && donchianBreakout && Portfolio.IsFlat(Config.MarketKey))
        {
            // Pure-decimal inverse-ATR position sizing (zero double/float arithmetic)
            decimal rawQty = Config.TargetAtrDollarRisk / atr;
            decimal clampedQty = Math.Clamp(rawQty, Config.MinPositionQty, Config.MaxPositionQty);
            decimal finalQty = Math.Round(clampedQty, 4, MidpointRounding.ToZero);

            if (finalQty >= Config.MinPositionQty)
            {
                _barsHeld = 0;
                SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(finalQty)));
            }
        }
    }

    protected override void OnOrderFilled(OrderFilled e) =>
        Log.LogInformation("Filled {Side} {Qty} @ {Px} ({Liquidity})", e.OrderSide, e.LastQty, e.LastPx, e.LiquiditySide);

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
