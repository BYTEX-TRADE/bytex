using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Slx202.Kalman;

internal sealed class KalmanStrategy(Settings settings) : Strategy<Settings>(settings)
{
    private readonly SynchronizedBars _bars = new(settings.Series);
    private HedgeFilter _filter = new(settings);
    private Instrument _sol = null!;
    private Instrument _eth = null!;
    private Forecast? _previous;
    private int _tilt;
    private int _age;
    private bool _liquidating;

    protected override void OnStart()
    {
        _sol = RequireSpot(Config.Series[0]);
        _eth = RequireSpot(Config.Series[1]);
        foreach (CandleSeries series in Config.Series)
        {
            SubscribeBars(series);
        }
    }

    private CurrencyPair RequireSpot(CandleSeries series) =>
        Cache.Instrument(series.MarketKey) as CurrencyPair ?? throw new InvalidOperationException($"Missing spot {series}.");

    protected override void OnBar(Bar bar)
    {
        if (!_bars.Accept(bar))
        {
            return;
        }

        if (_bars.Gap)
        {
            _previous = null;
            _filter = new HedgeFilter(Config);
            _liquidating = true;
        }

        // No component of this close enters the trading signal. The new close is used only for preflight checks.
        if (bar.EventTime.Value >= Config.FlattenAt)
        {
            _liquidating = true;
            Reduce();
            return;
        }

        if (Cache.OrdersInflight(strategyId: StrategyId).Count == 0 && Cache.OrdersOpenCount(strategyId: StrategyId) == 0)
        {
            Decide();
        }

        _previous = _filter.Observe(_bars.Closes[0], _bars.Closes[1]);
    }

    private void Decide()
    {
        var positions = Cache.PositionsOpen(strategyId: StrategyId);
        if (_liquidating || positions.Count == 1 || (positions.Count > 0 && _tilt == 0))
        {
            Reduce();
            return;
        }

        if (_previous is not { } f)
        {
            return;
        }

        bool unstable = f.Energy >= Config.VarianceLimit || Math.Abs(f.Z) >= Config.StopZ ||
                        f.Beta - 2m * f.BetaError <= 0m || f.Beta > 3m;
        if (positions.Count > 0)
        {
            _age++;
            if (unstable || _tilt * f.Z >= -Config.ExitZ || _age >= Config.MaxBars)
            {
                Reduce();
            }

            return;
        }

        if (unstable || Math.Abs(f.Z) < Config.EntryZ)
        {
            return;
        }

        // A delta of (+u, -beta*u) about a funded 35/35 benchmark, reversed for rich SOL.
        // Each sleeve stays in [5%,65%] and total planned notional never exceeds Capital.
        int direction = -Math.Sign(f.Z);
        decimal shift = direction * 0.30m / Math.Max(1m, f.Beta);
        decimal solMark = f.Sol;
        decimal ethMark = f.Eth;
        Quantity sol = _sol.MakeQuantity(Config.Capital * (0.35m + shift) / solMark);
        Quantity eth = _eth.MakeQuantity(Config.Capital * (0.35m - f.Beta * shift) / ethMark);
        decimal free = Portfolio.Account(_sol.Id.Venue)?.BalanceFree(_sol.QuoteCurrency)?.Amount ?? 0m;
        decimal cost = sol.Value * _bars.Closes[0] + eth.Value * _bars.Closes[1];
        if (sol.Value * _bars.Closes[0] < 10m || eth.Value * _bars.Closes[1] < 10m || free < 1.01m * cost)
        {
            return;
        }

        _tilt = direction;
        _age = 0;
        SubmitOrder(OrderFactory.Market(_sol.Id, OrderSide.Buy, sol));
        SubmitOrder(OrderFactory.Market(_eth.Id, OrderSide.Buy, eth));
    }

    private void Reduce()
    {
        _liquidating = true;
        if (Cache.OrdersInflight(strategyId: StrategyId).Count > 0 || Cache.OrdersOpenCount(strategyId: StrategyId) > 0)
        {
            return;
        }

        CloseAllPositions(_sol.Id);
        CloseAllPositions(_eth.Id);
        _tilt = 0;
        _liquidating = Cache.PositionsOpen(strategyId: StrategyId).Count > 0;
    }
}
