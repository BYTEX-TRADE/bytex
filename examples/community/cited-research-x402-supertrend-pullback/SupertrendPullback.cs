using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace StarryuB.SupertrendPullback;

/// <summary>Settings for <see cref="SupertrendPullback"/>.</summary>
public sealed record SupertrendPullbackConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public decimal TradeSize { get; init; } = 0.5m;

    public int SupertrendPeriod { get; init; } = 10;

    public decimal SupertrendMultiplier { get; init; } = 3m;

    public int RsiPeriod { get; init; } = 14;

    public decimal RsiFloor { get; init; } = 45m;

    public int AtrPeriod { get; init; } = 14;

    public decimal AtrStopMultiple { get; init; } = 2m;

    public int MaxBarsInTrade { get; init; } = 90;
}

/// <summary>
/// Buys a pullback inside an established uptrend. Supertrend sets the regime, RSI has to dip
/// below a floor and then climb back over it while the regime is still up, and the trade is
/// closed by the Supertrend flip, an ATR stop from the entry price, or a bar-count time stop.
/// Long only, one position at a time.
/// </summary>
public sealed class SupertrendPullback : Strategy<SupertrendPullbackConfig>
{
    private readonly Supertrend _supertrend;
    private readonly RelativeStrengthIndex _rsi;
    private readonly AverageTrueRange _atr;
    private Instrument? _instrument;
    private decimal _entryPrice;
    private decimal _stopPrice;
    private int _barsHeld;
    private bool _rsiWasBelowFloor;

    public SupertrendPullback(SupertrendPullbackConfig config)
        : base(config)
    {
        _supertrend = new Supertrend(config.SupertrendPeriod, config.SupertrendMultiplier);
        _rsi = new RelativeStrengthIndex(config.RsiPeriod);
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

        RegisterIndicatorForBars(Config.CandleSeries, _supertrend);
        RegisterIndicatorForBars(Config.CandleSeries, _rsi);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || _supertrend.Direction == 0 || !_rsi.IsInitialized || !_atr.IsInitialized)
        {
            return;
        }

        decimal close = bar.Close.Value;

        if (Portfolio.IsFlat(Config.MarketKey))
        {
            bool uptrend = _supertrend.Direction > 0;
            bool recovered = _rsiWasBelowFloor && _rsi.Value >= Config.RsiFloor;
            if (uptrend && recovered)
            {
                SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(Config.TradeSize)));
            }
        }
        else if (Portfolio.IsNetLong(Config.MarketKey))
        {
            _barsHeld++;
            bool regimeGone = _supertrend.Direction < 0;
            bool stopped = close <= _stopPrice;
            bool tooOld = _barsHeld >= Config.MaxBarsInTrade;
            if (regimeGone || stopped || tooOld)
            {
                CloseAllPositions(Config.MarketKey);
            }
        }

        _rsiWasBelowFloor = _rsi.Value < Config.RsiFloor;
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.OrderSide is { } side && side == OrderSide.Buy && _atr.Value > 0m)
        {
            _entryPrice = e.LastPx.Value;
            _stopPrice = _entryPrice - (Config.AtrStopMultiple * _atr.Value);
            _barsHeld = 0;
            Log.LogInformation("Long {Qty} at {Px}, stop {Stop}", e.LastQty, _entryPrice, _stopPrice);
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
}
