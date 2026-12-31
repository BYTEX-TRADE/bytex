using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace ExitPilot.Tests;

/// <summary>Tries to sell the ETH every hour while it is still in the queue.</summary>
internal sealed class ImpatientOwner() : Strategy(new StrategyConfig { StrategyId = new StrategyId(Name) })
{
    public const string Name = "Impatient-001";

    private const long From = Scenario.Start + (7 * Scenario.Hour);
    private const long To = Scenario.Start + (3 * Scenario.Day);

    public List<string> Answers { get; } = [];

    protected override void OnStart() => SubscribeBars(Markets.Minutes(Markets.Spot().Id));

    protected override void OnBar(Bar bar)
    {
        long time = bar.EventTime.ToSeconds();
        if (time >= From && time < To && time % Scenario.Hour == 0)
        {
            SubmitOrder(OrderFactory.Market(bar.CandleSeries.MarketKey, OrderSide.Sell, new Quantity(32m, 4)));
        }
    }

    protected override void OnOrderDenied(OrderDenied e) => Answers.Add(e.Reason);
}
