using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;

namespace Bytex.Community.VolTargetTrend;

public sealed record VolTargetTrendConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int BreakoutPeriod { get; init; } = 55;

    public int AtrPeriod { get; init; } = 14;

    /// <summary>Quote currency risked per trade, measured from entry to the chandelier stop.</summary>
    public decimal RiskPerTrade { get; init; } = 500m;

    /// <summary>Stop distance in ATR multiples.</summary>
    public decimal StopAtr { get; init; } = 2m;

    /// <summary>A ceiling on size, so a very quiet tape cannot ask for an enormous position.</summary>
    public decimal MaxQuantity { get; init; } = 2m;

    /// <summary>A ceiling on notional, so the sizing rule cannot ask for more than the account can pay for.</summary>
    public decimal MaxNotional { get; init; } = 50000m;
}

/// <summary>
/// Buys a break of the highest high of the last <see cref="VolTargetTrendConfig.BreakoutPeriod"/> bars
/// and sizes the position so that a stop at <see cref="VolTargetTrendConfig.StopAtr"/> ATR below the
/// entry costs <see cref="VolTargetTrendConfig.RiskPerTrade"/> of the quote currency. The exit is a
/// chandelier: the highest high since entry less the same ATR multiple. Volatility therefore moves the
/// size and the stop together, which is the point - a quiet market gets a larger position for the same
/// risk, a violent one gets a smaller one.
/// </summary>
public sealed class VolTargetTrend : Strategy<VolTargetTrendConfig>
{
    private readonly AverageTrueRange _atr;
    private readonly Queue<decimal> _recentHighs = new();

    private decimal _highestSinceEntry;
    private Instrument? _instrument;
    private bool _awaitingFill;

    public VolTargetTrend(VolTargetTrendConfig config)
        : base(config)
    {
        _atr = new AverageTrueRange(config.AtrPeriod);
    }

    protected override void OnStart()
    {
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (!_atr.IsInitialized)
        {
            Remember(bar);
            return;
        }

        decimal close = bar.Close.Value;
        _instrument ??= Cache.Instrument(Config.MarketKey);

        if (Portfolio.IsFlat(Config.MarketKey))
        {
            decimal priorHigh = HighestOfRecent();
            if (_recentHighs.Count >= Config.BreakoutPeriod && priorHigh > 0m && close > priorHigh)
            {
                Enter(bar, close);
            }
        }
        else if (Portfolio.IsNetLong(Config.MarketKey))
        {
            _highestSinceEntry = Math.Max(_highestSinceEntry, bar.High.Value);
            decimal stop = _highestSinceEntry - (Config.StopAtr * _atr.Value);
            if (close < stop)
            {
                CloseAllPositions(Config.MarketKey);
            }
        }

        Remember(bar);
    }

    private void Enter(Bar bar, decimal close)
    {
        if (_instrument is null || _awaitingFill)
        {
            return;
        }

        decimal stopDistance = Config.StopAtr * _atr.Value;
        if (stopDistance <= 0m)
        {
            return;
        }

        decimal riskSize = Config.RiskPerTrade / stopDistance;
        decimal notionalSize = close > 0m ? Config.MaxNotional / close : 0m;
        decimal size = Math.Min(Math.Min(Config.MaxQuantity, riskSize), notionalSize);
        Quantity quantity = _instrument.MakeQuantity(size);
        if (quantity.Value <= 0m)
        {
            return;
        }

        SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, quantity));
        _awaitingFill = true;
        _highestSinceEntry = Math.Max(bar.High.Value, close);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        _awaitingFill = false;
        base.OnOrderFilled(e);
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        _awaitingFill = false;
        base.OnOrderRejected(e);
    }

    protected override void OnOrderDenied(OrderDenied e)
    {
        _awaitingFill = false;
        base.OnOrderDenied(e);
    }

    private void Remember(Bar bar)
    {
        _recentHighs.Enqueue(bar.High.Value);
        while (_recentHighs.Count > Config.BreakoutPeriod)
        {
            _recentHighs.Dequeue();
        }
    }

    private decimal HighestOfRecent()
    {
        decimal highest = 0m;
        foreach (decimal high in _recentHighs)
        {
            if (high > highest)
            {
                highest = high;
            }
        }

        return highest;
    }
}
