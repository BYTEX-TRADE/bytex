using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Examples.Oracle;

public sealed record OracleRiskParameters
{
    public decimal RiskPerTradePercent { get; init; } = 0.5m;

    public decimal StopLossAtrMultiple { get; init; } = 2m;

    public decimal TakeProfitAtrMultiple { get; init; } = 3m;

    public decimal MaximumPositionSize { get; init; } = 0.02m;

    public decimal MaximumExposure { get; init; } = 1_000m;

    public int MaximumSimultaneousPositions { get; init; } = 1;

    public int MaximumOpenOrders { get; init; } = 3;

    public int ConsecutiveLossesBeforeCooldown { get; init; } = 2;

    public int CooldownBars { get; init; } = 10;

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(RiskPerTradePercent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(RiskPerTradePercent, 100m);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(StopLossAtrMultiple);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(TakeProfitAtrMultiple);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaximumPositionSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaximumExposure);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaximumSimultaneousPositions, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaximumOpenOrders, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(ConsecutiveLossesBeforeCooldown, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(CooldownBars);
    }
}

public static class OracleRiskManager
{
    public static OracleRiskAssessment Assess(
        Instrument instrument,
        Account? account,
        OracleMarketFeatures features,
        decimal targetPrice,
        decimal currentGrossPositionSize,
        decimal currentExposure,
        OracleRiskParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(parameters);
        parameters.Validate();

        Quantity zero = Quantity.Zero(instrument.SizePrecision);
        ArgumentOutOfRangeException.ThrowIfNegative(currentGrossPositionSize);
        ArgumentOutOfRangeException.ThrowIfNegative(currentExposure);
        if (!features.HasSufficientData)
        {
            return Rejected(zero, OracleRejectionReason.InsufficientData);
        }

        if (features.IsStale)
        {
            return Rejected(zero, OracleRejectionReason.StaleMarketData);
        }

        if (!features.HasValidPrices || targetPrice <= features.Close)
        {
            return Rejected(zero, OracleRejectionReason.InvalidPrice);
        }

        if (instrument.IsInverse)
        {
            return Rejected(zero, OracleRejectionReason.UnsupportedInstrument);
        }

        if (!HasCurrencyCode(instrument.BaseCurrency) ||
            !HasCurrencyCode(instrument.QuoteCurrency) ||
            !HasCurrencyCode(instrument.SettlementCurrency))
        {
            return Rejected(zero, OracleRejectionReason.InvalidCurrencyConfiguration);
        }

        if (!instrument.SettlementCurrency.Equals(instrument.QuoteCurrency))
        {
            return Rejected(zero, OracleRejectionReason.UnsupportedSettlementCurrency);
        }

        Money? freeBalance = account?.BalanceFree(instrument.QuoteCurrency);
        if (freeBalance is not { Amount: > 0m })
        {
            return Rejected(zero, OracleRejectionReason.AccountUnavailable);
        }

        decimal stop = features.Close - features.Atr * parameters.StopLossAtrMultiple;
        decimal stopDistance = features.Close - stop;
        decimal reward = targetPrice - features.Close;
        if (stop <= 0m || stopDistance <= 0m || reward <= 0m || instrument.Multiplier.Value <= 0m)
        {
            return Rejected(zero, OracleRejectionReason.InvalidPrice);
        }

        Price stopPrice = instrument.MakePrice(stop);
        Price takeProfitPrice = instrument.MakePrice(targetPrice);
        decimal roundedRisk = features.Close - stopPrice.Value;
        decimal roundedReward = takeProfitPrice.Value - features.Close;
        if (stopPrice.Value <= 0m || roundedRisk <= 0m || roundedReward <= 0m)
        {
            return Rejected(zero, OracleRejectionReason.InvalidPrice);
        }

        decimal riskReward = roundedReward / roundedRisk;
        decimal riskBudget = freeBalance.Value.Amount * parameters.RiskPerTradePercent / 100m;
        decimal riskPerUnit = roundedRisk * instrument.Multiplier.Value;
        decimal riskQuantity = riskBudget / riskPerUnit;
        decimal remainingPosition = parameters.MaximumPositionSize - currentGrossPositionSize;
        decimal remainingExposure = parameters.MaximumExposure - currentExposure;
        decimal notionalPerUnit = features.Close * instrument.Multiplier.Value;

        if (remainingPosition <= 0m || remainingExposure <= 0m)
        {
            return new OracleRiskAssessment(
                false, zero, stopPrice, takeProfitPrice, riskReward, null, riskBudget,
                [remainingPosition <= 0m ? OracleRejectionReason.PositionLimit : OracleRejectionReason.ExposureLimit]);
        }

        decimal quantityValue = Math.Min(riskQuantity, remainingPosition);
        quantityValue = Math.Min(quantityValue, remainingExposure / notionalPerUnit);
        quantityValue = Math.Min(quantityValue, freeBalance.Value.Amount / notionalPerUnit);
        Quantity quantity = instrument.MakeQuantity(quantityValue);
        if (quantity.Value <= 0m || (instrument.MinQuantity is { } minimum && quantity < minimum))
        {
            return Rejected(
                zero, OracleRejectionReason.QuantityBelowMinimum, stopPrice, takeProfitPrice,
                riskReward, riskBudget);
        }

        decimal actualNotional = quantity.Value * notionalPerUnit;
        if (actualNotional > remainingExposure || actualNotional > freeBalance.Value.Amount)
        {
            return Rejected(
                zero, OracleRejectionReason.ExposureLimit, stopPrice, takeProfitPrice,
                riskReward, riskBudget);
        }

        decimal estimatedRisk = quantity.Value * riskPerUnit;
        if (estimatedRisk > riskBudget)
        {
            return Rejected(
                zero, OracleRejectionReason.QuantityBelowMinimum, stopPrice, takeProfitPrice,
                riskReward, riskBudget);
        }

        return new OracleRiskAssessment(
            true, quantity, stopPrice, takeProfitPrice, riskReward, estimatedRisk, riskBudget, []);
    }

    private static OracleRiskAssessment Rejected(
        Quantity quantity,
        OracleRejectionReason reason,
        Price? stop = null,
        Price? target = null,
        decimal? riskReward = null,
        decimal? riskBudget = null) =>
        new(false, quantity, stop, target, riskReward, null, riskBudget, [reason]);

    private static bool HasCurrencyCode(Currency? currency) =>
        currency is not null && !string.IsNullOrWhiteSpace(currency.Code);
}
