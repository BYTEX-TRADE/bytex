using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using static Slx202.FundingCarry.Import;

namespace Slx202.FundingCarry;

public sealed record CarryConfig : StrategyConfig
{
    public required int ProjectionDays { get; init; }

    public required decimal LegBudget { get; init; }

    public required UnixNanos WindDown { get; init; }
}

/// <summary>
/// A funding decision is made at the first common hourly close strictly after publication.
/// The spot fill establishes inventory. Only then is the short sized, using the net position.
/// </summary>
public sealed class CarryStrategy : Strategy<CarryConfig>
{
    // With 10 bp taken in base on EACH side, buying 0.1001 and selling 0.0999
    // move the position by exactly +/-0.09999990 ETH. Both orders are on the spot grid.
    private const decimal BuyLot = 0.1001m;
    private const decimal BaseRate = 0.001m;
    private const decimal SwapLot = 0.001m;
    private const decimal RoundTrip = 2m * (BaseRate + 0.0005m + 2m * 0.0001m);
    private const long Hour = UnixNanos.NanosPerHour;
    private readonly Queue<decimal> _rates = new();
    private long _published;
    private long _processed;
    private long _lastPair;
    private Bar? _spot;
    private Bar? _swap;
    private bool _trimmed;
    private bool _exit;

    public CarryStrategy(CarryConfig config) : base(config)
    {
        if (config.ProjectionDays <= 0 || config.LegBudget <= 0 || config.WindDown.Value <= 0)
        {
            throw new ArgumentException("Positive carry horizon, budget and cutoff required.", nameof(config));
        }
    }

    protected override void OnStart()
    {
        if (RunningIn != TradingEnvironment.Backtest || Cache.Instrument(Spot)?.SizeIncrement.Value != 0.0001m ||
            Cache.Instrument(Swap)?.SizeIncrement.Value != SwapLot)
        {
            throw new InvalidOperationException("Requires the two pinned ETH markets and synchronous backtest execution.");
        }

        SubscribeBars(Hourly(Spot));
        SubscribeBars(Hourly(Swap));
        SubscribeFundingRates(Swap);
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        long stamp = update.EventTime.Value;
        if (update.MarketKey != Swap || stamp <= _published)
        {
            return;
        }

        if (Math.Abs(stamp - _published - 8 * Hour) > UnixNanos.NanosPerMinute)
        {
            _rates.Clear();
        }
        _published = stamp;
        _rates.Enqueue(update.Rate);
        if (_rates.Count > 9)
        {
            _rates.Dequeue();
        }
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.CandleSeries.MarketKey == Spot)
        {
            _spot = bar;
        }
        else
        {
            _swap = bar;
        }

        long now = bar.EventTime.Value;
        if (_spot is not { } cashBar || _swap is not { } swapBar || cashBar.EventTime != swapBar.EventTime || now <= _lastPair)
        {
            return;
        }

        bool gap = _lastPair != 0 && now - _lastPair != Hour;
        _lastPair = now;
        decimal spot = cashBar.Close.Value;
        decimal perp = swapBar.Close.Value;
        decimal held = Net(Spot);
        decimal hedge = Net(Swap);
        bool fresh = _published > _processed && _published < now;
        if (fresh)
        {
            _processed = _published;
        }

        // No transfers. Retreat before a widening basis or an appreciated short uses the margin buffer.
        if (_exit || gap || _rates.Count < 9 || now - _published > 9 * Hour || now >= Config.WindDown.Value ||
            Math.Abs(perp / spot - 1m) > 0.01m || -hedge * perp > 2m * Config.LegBudget ||
            Math.Abs(held + hedge) > SwapLot / 2m)
        {
            Unwind();
            return;
        }

        if (!fresh)
        {
            return;
        }

        decimal[] recent = _rates.TakeLast(3).ToArray();
        decimal projectedApr = _rates.Average() * 3m * 365m;
        decimal hurdleApr = RoundTrip * 365m / Config.ProjectionDays;
        if (held == 0m)
        {
            if (projectedApr > hurdleApr && recent.All(r => r > 0m))
            {
                decimal budget = Math.Min(Config.LegBudget, 0.20m * Math.Min(Free(Spot), Free(Swap)));
                // Even lot count keeps a half sale exact in base, including its prospective fee.
                decimal gross = 2m * BuyLot * decimal.Floor(budget / (2m * BuyLot * Math.Max(spot, perp)));
                if (gross > 0m && gross * Math.Min(spot, perp) >= 60m)
                {
                    _trimmed = false;
                    TradeSpot(OrderSide.Buy, gross);
                    if (!MatchShort())
                    {
                        Unwind();
                    }
                }
            }
        }
        else if (recent.Sum() <= 0m || recent.Count(r => r < 0m) >= 2 || projectedApr <= 0m)
        {
            Unwind();
        }
        else if (!_trimmed && recent[^1] < 0m)
        {
            ReduceSpot(held / 2m);
            _trimmed = Net(Spot) < held;
            if (!MatchShort())
            {
                Unwind();
            }
        }
    }

    private decimal Net(MarketKey market) =>
        Cache.PositionsOpen(marketKey: market, strategyId: StrategyId).Sum(p => p.SignedQuantity);

    private decimal Free(MarketKey market) =>
        Cache.AccountForVenue(market.Venue)?.BalanceFree(Currencies.USDT)?.Amount ?? 0m;

    private void TradeSpot(OrderSide side, decimal quantity) =>
        SubmitOrder(OrderFactory.Market(Spot, side, new Quantity(quantity, 4), TimeInForce.Fok));

    private void ReduceSpot(decimal inventory)
    {
        // Net(Spot) already accounts for the buy fee. Reserve only the NEW sale's commission.
        decimal sale = inventory / (1m + BaseRate);
        if (sale % 0.0001m != 0m)
        {
            throw new InvalidOperationException("Unexpected base fee or partial lot. Reconcile before trading.");
        }
        TradeSpot(OrderSide.Sell, sale);
    }

    private bool MatchShort()
    {
        decimal actual = Net(Spot);
        decimal desired = -SwapLot * decimal.Round(actual / SwapLot, 0, MidpointRounding.ToEven);
        decimal delta = desired - Net(Swap);
        if (delta != 0m)
        {
            SubmitOrder(OrderFactory.Market(Swap, delta < 0m ? OrderSide.Sell : OrderSide.Buy,
                new Quantity(Math.Abs(delta), 3), TimeInForce.Fok, reduceOnly: delta > 0m));
        }
        return Net(Swap) == desired;
    }

    private void Unwind()
    {
        decimal held = Net(Spot);
        if (held > 0m)
        {
            ReduceSpot(held);
        }
        // A refused spot sale leaves the old hedge in place. Retry on the next joined close.
        _exit = !MatchShort() || Net(Spot) != 0m;
    }
}
