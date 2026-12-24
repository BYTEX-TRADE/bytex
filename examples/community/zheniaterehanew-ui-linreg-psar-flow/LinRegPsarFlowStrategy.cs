using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.LinRegPsarFlow;

public sealed record LinRegPsarFlowConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int LinRegPeriod { get; init; } = 24;

    public decimal MinRSquared { get; init; } = 0.45m;

    public int MfiPeriod { get; init; } = 14;

    public decimal MfiEntryFloor { get; init; } = 52m;

    public decimal MfiOverboughtCap { get; init; } = 82m;

    public decimal PsarStep { get; init; } = 0.02m;

    public decimal PsarMaximum { get; init; } = 0.2m;

    public int AtrPeriod { get; init; } = 14;

    public decimal TargetAtrDollarRisk { get; init; } = 150m;

    public decimal MinPositionQty { get; init; } = 0.05m;

    public decimal MaxPositionQty { get; init; } = 1.0m;

    public int MinHoldBars { get; init; } = 6;
}

/// <summary>
/// Long-only statistical trend-quality strategy combining <c>LinearRegression</c> (<c>Slope</c> and
/// <c>RSquared</c> fit filter), <c>MoneyFlowIndex</c> volume-weighted demand confirmation,
/// <c>ParabolicSar</c> adaptive trailing stop, and pure-decimal inverse-ATR position sizing.
/// </summary>
public sealed class LinRegPsarFlowStrategy : Strategy<LinRegPsarFlowConfig>
{
    private readonly LinearRegression _linReg;
    private readonly MoneyFlowIndex _mfi;
    private readonly ParabolicSar _psar;
    private readonly AverageTrueRange _atr;

    private Instrument? _instrument;
    private int _barsHeld;

    public LinRegPsarFlowStrategy(LinRegPsarFlowConfig config)
        : base(config)
    {
        _linReg = new LinearRegression(config.LinRegPeriod);
        _mfi = new MoneyFlowIndex(config.MfiPeriod);
        _psar = new ParabolicSar(config.PsarStep, config.PsarMaximum);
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

        RegisterIndicatorForBars(Config.CandleSeries, _linReg);
        RegisterIndicatorForBars(Config.CandleSeries, _mfi);
        RegisterIndicatorForBars(Config.CandleSeries, _psar);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || !_linReg.IsInitialized || !_mfi.IsInitialized || !_psar.IsInitialized || !_atr.IsInitialized)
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
            bool psarBearish = _barsHeld >= Config.MinHoldBars && _psar.Direction < 0;
            bool slopeBreakdown = _barsHeld >= Config.MinHoldBars && _linReg.Slope < 0m && close < _linReg.Value;

            if (psarBearish || slopeBreakdown)
            {
                CloseAllPositions(Config.MarketKey);
                _barsHeld = 0;
            }

            return;
        }

        bool cleanUptrend = _linReg.Slope > 0m && _linReg.RSquared >= Config.MinRSquared && close >= _linReg.Value;
        bool healthyDemand = _mfi.Value >= Config.MfiEntryFloor && _mfi.Value <= Config.MfiOverboughtCap;
        bool psarBullish = _psar.Direction > 0;

        if (cleanUptrend && healthyDemand && psarBullish && Portfolio.IsFlat(Config.MarketKey))
        {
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
