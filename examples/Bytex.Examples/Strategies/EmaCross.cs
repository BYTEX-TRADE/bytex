using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Examples.Strategies;

public sealed record EmaCrossConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int FastPeriod { get; init; } = 10;

    public int SlowPeriod { get; init; } = 20;

    public decimal TradeSize { get; init; } = 1m;
}

/// <summary>
/// Goes long when the fast EMA crosses above the slow EMA and flat when it crosses below.
/// </summary>
public sealed class EmaCross : Strategy<EmaCrossConfig>
{
    private readonly ExponentialMovingAverage _fast;
    private readonly ExponentialMovingAverage _slow;
    private Instrument? _instrument;

    public EmaCross(EmaCrossConfig config)
        : base(config)
    {
        _fast = new ExponentialMovingAverage(config.FastPeriod);
        _slow = new ExponentialMovingAverage(config.SlowPeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            // Stop is only legal once startup has completed. Remain idle and
            // let the host end the strategy through the normal stop lifecycle.
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _fast);
        RegisterIndicatorForBars(Config.CandleSeries, _slow);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (!_fast.IsInitialized || !_slow.IsInitialized || _instrument is null)
        {
            return;
        }

        // Only this strategy's own positions: Portfolio answers for the whole account, and CloseAllPositions
        // leaves another strategy's position alone. A position no strategy claimed (EXTERNAL, as reconciliation
        // books one found at the venue after a restart) still blocks a new entry, so it is not added to.
        IReadOnlyList<Position> own = Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId);
        if (_fast.Value > _slow.Value)
        {
            if (own.Count == 0 && Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId.External).Count == 0)
            {
                SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(Config.TradeSize)));
            }
        }
        else if (_fast.Value < _slow.Value)
        {
            if (own.Any(position => position.IsLong))
            {
                CloseAllPositions(Config.MarketKey);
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
