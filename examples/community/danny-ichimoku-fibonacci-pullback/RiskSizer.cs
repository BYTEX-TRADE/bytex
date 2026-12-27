using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Community.IFP;

/// <summary>Sizes linear contracts from settlement-currency equity and a stop distance.</summary>
public static class RiskSizer
{
    public static Quantity? Calculate(Instrument instrument, Money balance, Money unrealizedPnl,
        Price entry, Price stop, bool isLong, decimal riskFraction = 0.01m, decimal? estimatedFeeRate = null)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        if (instrument.IsInverse || balance.Currency != instrument.SettlementCurrency || unrealizedPnl.Currency != balance.Currency) return null;
        if (riskFraction <= 0m || entry.Value <= 0m || stop.Value <= 0m || (isLong ? stop.Value >= entry.Value : stop.Value <= entry.Value)) return null;
        decimal equity = balance.Amount + unrealizedPnl.Amount;
        if (equity <= 0m) return null;
        decimal fee = estimatedFeeRate ?? instrument.TakerFee;
        if (fee < 0m) return null;
        decimal multiplier = instrument.Multiplier.Value;
        decimal perUnitRisk = Math.Abs(entry.Value - stop.Value) * multiplier + (entry.Value + stop.Value) * multiplier * fee;
        if (perUnitRisk <= 0m) return null;
        Quantity quantity = instrument.MakeQuantity(equity * riskFraction / perUnitRisk, roundDown: true);
        if (quantity.Value <= 0m || (instrument.MinQuantity is { } min && quantity.Value < min.Value) || (instrument.MaxQuantity is { } max && quantity.Value > max.Value)) return null;
        Money notional = instrument.NotionalValue(quantity, entry);
        if ((instrument.MinNotional is { } minNotional && (notional.Currency != minNotional.Currency || notional.Amount < minNotional.Amount)) ||
            (instrument.MaxNotional is { } maxNotional && (notional.Currency != maxNotional.Currency || notional.Amount > maxNotional.Amount))) return null;
        return quantity;
    }
}
