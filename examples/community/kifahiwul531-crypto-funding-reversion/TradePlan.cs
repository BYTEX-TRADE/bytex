using Bytex.Core.Model;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Community.FundingReversion;

/// <summary>One passive retest with an ATR stop and a fixed return-to-mean target.</summary>
public sealed record TradePlan(OrderSide Side, Quantity Size, Price Entry, Price Stop, Price Target)
{
    public static TradePlan? Create(FundingReversionConfig config, CryptoPerpetual instrument, OrderSide side,
        decimal equity, decimal close, decimal ema, decimal atr)
    {
        int direction = side == OrderSide.Buy ? 1 : -1;
        Price entry = instrument.MakePrice(close - direction * config.RetestAtr * atr);
        Price stop = instrument.MakePrice(entry.Value - direction * config.StopAtr * atr);
        Price target = instrument.MakePrice(ema);
        if (equity <= 0m || atr <= 0m || entry.Value <= 0m || stop.Value <= 0m || target.Value <= 0m ||
            direction * (close - entry.Value) <= 0m || direction * (entry.Value - stop.Value) <= 0m ||
            direction * (target.Value - entry.Value) <= 0m)
        {
            return null;
        }

        // Budget from the executable tick prices. Include both fees, without assuming any maker rebate.
        decimal fees = entry.Value * Math.Max(0m, instrument.MakerFee) + stop.Value * Math.Max(0m, instrument.TakerFee);
        decimal riskPerUnit = (Math.Abs(entry.Value - stop.Value) + fees) * instrument.Multiplier.Value;
        decimal notionalPerUnit = entry.Value * instrument.Multiplier.Value;
        decimal budget = equity * config.RiskFraction;
        decimal cap = Math.Min(config.MaxNotional, equity * config.MaxLeverage);
        cap = Math.Min(cap, instrument.MaxNotional?.Amount ?? decimal.MaxValue);
        decimal requested = Math.Min(budget / riskPerUnit, cap / notionalPerUnit);
        Quantity size = instrument.MakeQuantity(Math.Min(requested, instrument.MaxQuantity?.Value ?? decimal.MaxValue));

        // Even division rounded up by a fraction of a lot must never breach a cap.
        if (size.Value * riskPerUnit > budget || size.Value * notionalPerUnit > cap)
        {
            size = instrument.MakeQuantity(size.Value - instrument.SizeIncrement.Value);
        }

        if (size.IsZero || size.Value < (instrument.MinQuantity?.Value ?? 0m) ||
            size.Value * notionalPerUnit < (instrument.MinNotional?.Amount ?? 0m))
        {
            return null;
        }

        return new TradePlan(side, size, entry, stop, target);
    }

    /// <summary>Tighten at a completed close only. The venue keeps the best trigger reached so far.</summary>
    public static Price? Tighten(FundingReversionConfig config, Instrument instrument, bool isLong,
        decimal entry, decimal entryAtr, decimal close, decimal currentStop)
    {
        int direction = isLong ? 1 : -1;
        if (direction * (close - entry) < config.BreakevenAtr * entryAtr)
        {
            return null;
        }

        // Solve gross profit = entry fee + exit fee, then round in the profitable direction.
        decimal neutral = entry * (1m + direction * instrument.MakerFee) / (1m - direction * instrument.TakerFee);
        decimal trail = close - direction * config.TrailAtr * entryAtr;
        decimal desired = isLong ? Math.Max(neutral, trail) : Math.Min(neutral, trail);
        Price next = instrument.MakePrice(desired);
        if (direction * (next.Value - neutral) < 0m)
        {
            next = instrument.MakePrice(next.Value + direction * instrument.PriceIncrement.Value);
        }

        return direction * (next.Value - currentStop) > 0m && direction * (close - next.Value) > 0m ? next : null;
    }
}
