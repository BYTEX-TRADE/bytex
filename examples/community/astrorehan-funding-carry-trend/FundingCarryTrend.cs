using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Astrorehan.FundingCarry;

public sealed class FundingCarryTrend : Strategy<FundingCarryTrendConfig>
{
    private const long FundingInterval = 8 * UnixNanos.NanosPerHour;
    private readonly ExponentialMovingAverage _fast;
    private readonly ExponentialMovingAverage _slow;
    private readonly AverageTrueRange _atr;
    private readonly RollingWindow _rates;
    private UnixNanos _lastFunding;
    private int _previousSignal;
    private decimal _trail;

    private MarketKey Market => Config.CandleSeries.MarketKey;

    public FundingCarryTrend(FundingCarryTrendConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.SlowBars, config.FastBars);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.EntryAtr);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.StopAtr);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.CrowdingRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.RiskFraction);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.RiskFraction, 1m);

        _fast = new ExponentialMovingAverage(config.FastBars);
        _slow = new ExponentialMovingAverage(config.SlowBars);
        _atr = new AverageTrueRange(config.AtrBars);
        _rates = new RollingWindow(config.FundingPeriods);
    }

    protected override void OnStart()
    {
        if (Cache.Instrument(Market) is not CryptoPerpetual { IsInverse: false })
        {
            throw new InvalidOperationException($"Expected a linear perpetual for {Market}.");
        }

        _fast.Reset();
        _slow.Reset();
        _atr.Reset();
        _rates.Clear();
        _lastFunding = UnixNanos.Zero;
        _previousSignal = 0;

        RegisterIndicatorForBars(Config.CandleSeries, _fast);
        RegisterIndicatorForBars(Config.CandleSeries, _slow);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
        SubscribeFundingRates(Market);
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (update.EventTime <= _lastFunding)
        {
            return;
        }

        // Never combine observations across a missing settlement.
        if (update.EventTime != _lastFunding.AddNanos(FundingInterval))
        {
            _rates.Clear();
        }

        _rates.Add(update.Rate);
        _lastFunding = update.EventTime;
    }

    protected override void OnBar(Bar bar)
    {
        // Bars precede same-time settlements in this replay, so the last rate can be exactly 8h old.
        if (bar.EventTime >= Config.FlattenAt || !_rates.IsFull || bar.EventTime > _lastFunding.AddNanos(FundingInterval))
        {
            Flatten();
            return;
        }

        if (!IndicatorsInitialized || _atr.Value <= 0m || bar.Close.Value <= 0m)
        {
            return;
        }

        decimal spread = _fast.Value - _slow.Value;
        int signal = Math.Abs(spread) >= Config.EntryAtr * _atr.Value ? Math.Sign(spread) : 0;
        // Consume the transition even if carry vetoes it or we already have a position.
        bool fresh = signal != 0 && signal != _previousSignal;
        _previousSignal = signal;

        if (Cache.OrdersInflight(marketKey: Market, strategyId: StrategyId).Count > 0
            || Cache.OrdersOpen(marketKey: Market, strategyId: StrategyId).Count > 0)
        {
            return;
        }

        Position? position = Cache.PositionsOpen(marketKey: Market, strategyId: StrategyId).SingleOrDefault();
        if (position is not null)
        {
            ManagePosition(position, bar.Close.Value, spread);
        }
        else if (fresh)
        {
            TryEnter(signal, bar.Close);
        }
    }

    private void TryEnter(int direction, Price close)
    {
        // Positive cost always denotes the paying side, including shorts at negative rates.
        decimal cost = direction * _rates.Average;
        if (cost >= Config.CrowdingRate)
        {
            Log.LogInformation("Skipped crowded {Side} at {Time} with mean rate {Rate}",
                direction > 0 ? "long" : "short", Clock.Timestamp, _rates.Average);
            return;
        }

        Instrument instrument = Cache.Instrument(Market)!;
        decimal balance = Portfolio.Account(Market.Venue)?.BalanceTotal(instrument.SettlementCurrency)?.Amount ?? 0m;
        decimal distance = Config.StopAtr * _atr.Value;
        decimal scale = 1m - Math.Max(cost, 0m) / (2m * Config.CrowdingRate);
        decimal riskSize = balance * Config.RiskFraction * scale / distance;
        decimal maxNotional = 0.5m * balance;
        Quantity size = instrument.MakeQuantity(Math.Min(riskSize, maxNotional / close.Value) / instrument.Multiplier.Value);
        if (size.IsZero || size < instrument.MinQuantity || size > instrument.MaxQuantity
            || instrument.NotionalValue(size, close) < instrument.MinNotional)
        {
            return;
        }

        _trail = close.Value - direction * distance;
        SubmitOrder(OrderFactory.Market(Market, direction > 0 ? OrderSide.Buy : OrderSide.Sell, size));
    }

    private void ManagePosition(Position position, decimal close, decimal spread)
    {
        int direction = position.IsLong ? 1 : -1;
        if (direction * spread <= 0m || direction * (close - _trail) <= 0m)
        {
            ClosePosition(position);
            return;
        }

        // A crowded holding gets half the room. A later funding reversal cannot loosen the stop.
        bool crowded = direction * _rates.Average >= Config.CrowdingRate;
        decimal distance = Config.StopAtr * _atr.Value * (crowded ? 0.5m : 1m);
        decimal candidate = close - direction * distance;
        _trail = position.IsLong ? Math.Max(_trail, candidate) : Math.Min(_trail, candidate);
    }

    private void Flatten()
    {
        CancelAllOrders(Market);
        CloseAllPositions(Market);
    }

    protected override void OnStop()
    {
        Flatten();
        UnsubscribeBars(Config.CandleSeries);
        UnsubscribeFundingRates(Market);
    }
}
