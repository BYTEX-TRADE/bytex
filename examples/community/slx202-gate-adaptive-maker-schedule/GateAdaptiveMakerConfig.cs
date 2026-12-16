using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Slx202.Gate;

public sealed record GateAdaptiveMakerConfig : StrategyConfig
{
    public static readonly MarketKey Market = MarketKey.Parse("bx-market:v2/GATE/BTC_USDT");
    public static readonly CandleSeries Series = CandleSeries.Parse("bx-candle:v2/GATE/BTC_USDT/hour/1/last/provider");

    public GateAdaptiveMakerConfig()
    {
        StrategyId = new StrategyId("Adaptive-11");
        UseHyphensInClientOrderIds = false;
    }

    public decimal RiskBudgetUsdt { get; init; } = 300m;

    public decimal NotionalCapUsdt { get; init; } = 25_000m;
}
