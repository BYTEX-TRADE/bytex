using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Slx202.QuoteMaker;

public sealed record MakerConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required decimal Clip { get; init; }

    public required decimal InventoryLimit { get; init; }

    public required decimal MaxDrawdownUsdt { get; init; }

    public required decimal Gamma { get; init; }

    public required decimal MicropriceWeight { get; init; }

    public required UnixNanos StopQuotingAt { get; init; }
}

/// <summary>A quote-only, netted linear swap book with a latched session loss limit.</summary>
public sealed class MicropriceMaker : Strategy<MakerConfig>
{
    private const long Second = UnixNanos.NanosPerSecond;
    private Instrument? _asset;
    private Order? _bid;
    private Order? _ask;
    private long _previous;
    private long _quietUntil;
    private int _samples;
    private decimal _lastMid;
    private decimal _variance;
    private decimal _netFlow;
    private decimal _highWater;
    private bool _halted;

    public MicropriceMaker(MakerConfig config) : base(config)
    {
        if (config.Clip <= 0m || config.InventoryLimit < config.Clip ||
            config.InventoryLimit % config.Clip != 0m || config.Gamma < 0m ||
            config.MaxDrawdownUsdt <= 0m || config.MicropriceWeight is < 0 or > 2 ||
            config.StopQuotingAt.Value <= 0)
        {
            throw new ArgumentException("Invalid quote, risk or session parameters.", nameof(config));
        }
    }

    protected override void OnStart()
    {
        _asset = Cache.Instrument(Config.MarketKey);
        if (RunningIn != TradingEnvironment.Backtest || _asset is not CryptoPerpetual ||
            _asset.IsInverse || _asset.Multiplier.Value != 1m || Config.Clip % _asset.SizeIncrement.Value != 0m ||
            _asset.SettlementCurrency != Currencies.USDT)
        {
            throw new InvalidOperationException("Requires an aligned clip and a linear unit USDT swap backtest.");
        }
        SubscribeQuoteTicks(Config.MarketKey);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        // A linear swap's signed trade flows plus signed inventory at the executable
        // side give marked P&L without mixing initial margin with trading losses.
        _netFlow += (e.IsBuy ? -1m : 1m) * e.LastQty.Value * e.LastPx.Value - e.Commission.Amount;
    }

    protected override void OnQuoteTick(QuoteTick tick)
    {
        long now = tick.EventTime.Value;
        if (_asset is null || tick.MarketKey != Config.MarketKey || now <= _previous)
        {
            return;
        }

        bool gap = _previous != 0 && now - _previous > 2 * Second;
        _previous = now;
        decimal q = Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId).Sum(p => p.SignedQuantity);
        decimal marked = _netFlow + q * (q > 0m ? tick.Bid.Value : tick.Ask.Value);
        _highWater = Math.Max(_highWater, marked);
        _halted |= now >= Config.StopQuotingAt.Value || gap || Math.Abs(q) > Config.InventoryLimit ||
            _highWater - marked >= Config.MaxDrawdownUsdt;
        if (_halted)
        {
            Pull();
            if (q != 0m)
            {
                CloseAllPositions(Config.MarketKey);
            }
            return;
        }

        decimal mid = tick.Mid.Value;
        decimal change = _samples == 0 ? 0m : mid - _lastMid;
        decimal priorSigma = Math.Max(0.06m, (decimal)Math.Sqrt((double)_variance));
        _lastMid = mid;
        _variance = 0.96m * _variance + 0.04m * change * change;
        _samples++;
        decimal depth = tick.BidSize.Value + tick.AskSize.Value;
        if (depth <= 0m || tick.Spread <= 0m || tick.Spread > 0.35m ||
            Math.Abs(change) > 4m * priorSigma ||
            Math.Abs(tick.BidSize.Value - tick.AskSize.Value) > 0.80m * depth)
        {
            _quietUntil = now + 5 * Second;
            Pull();
            return;
        }
        if (_samples <= 60 || now < _quietUntil)
        {
            return;
        }

        decimal micro = (tick.Ask.Value * tick.BidSize.Value + tick.Bid.Value * tick.AskSize.Value) / depth;
        decimal sigma = (decimal)Math.Sqrt((double)_variance);
        decimal varianceAtHorizon = 20m * _variance;
        decimal skew = Config.Gamma * varianceAtHorizon * q;
        decimal reservation = mid + Config.MicropriceWeight * (micro - mid) - skew;
        decimal halfWidth = tick.Spread / 2m + mid * _asset.MakerFee + 0.6m * sigma;
        decimal step = _asset.PriceIncrement.Value;
        decimal bid = Math.Min(tick.Bid.Value, step * decimal.Floor((reservation - halfWidth) / step));
        decimal ask = Math.Max(tick.Ask.Value, step * decimal.Ceiling((reservation + halfWidth) / step));

        // One outstanding child per side. Test worst-case inventory if just that side fills.
        decimal tolerance = Math.Max(0.25m, 0.9m * halfWidth);
        _bid = Maintain(_bid, OrderSide.Buy, bid, q + Config.Clip <= Config.InventoryLimit, tolerance, now);
        _ask = Maintain(_ask, OrderSide.Sell, ask, q - Config.Clip >= -Config.InventoryLimit, tolerance, now);
    }

    private Order? Maintain(Order? old, OrderSide side, decimal target, bool allowed, decimal tolerance, long now)
    {
        if (old is { IsClosed: false })
        {
            if (allowed && now - old.CreatedTime.Value < 12 * Second &&
                old.Price is { } price && Math.Abs(target - price.Value) < tolerance)
            {
                return old;
            }
            CancelOrder(old);
            if (!old.IsClosed)
            {
                return old;
            }
        }
        if (!allowed || _asset is null)
        {
            return null;
        }

        var order = OrderFactory.Limit(Config.MarketKey, side, _asset.MakeQuantity(Config.Clip),
            _asset.MakePrice(target), postOnly: true);
        SubmitOrder(order);
        return order;
    }

    private void Pull()
    {
        if (_bid is { IsClosed: false })
        {
            CancelOrder(_bid);
        }
        if (_ask is { IsClosed: false })
        {
            CancelOrder(_ask);
        }
    }
}
