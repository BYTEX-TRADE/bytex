using Bytex.Core.Adapters;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Adapters.Gate;

/// <summary>
/// Order routing and execution reporting for Gate's USDT-settled dated contracts.
/// <para>
/// Delivery shares signed sizes, zero-priced immediate-or-cancel market orders and
/// the <c>text</c> field with perpetuals. Cancellation and lookup require the numeric
/// venue ID returned on submission or reported by the delivery stream.
/// </para>
/// <para>
/// This market cannot amend an order. The
/// venue's delivery surface has no amend endpoint of any kind - no <c>PUT</c> on an order, no <c>PATCH</c>, no batch
/// amend - where spot amends with <c>PATCH</c> and perpetual futures with <c>PUT</c>. So an amendment is refused
/// here, which is what the family declares, and a strategy that resizes a protective order is told rather than left
/// believing it was resized.
/// </para>
/// </summary>
public sealed class GateDeliveryExecutionClient : GateFuturesExecutionClient
{
    public GateDeliveryExecutionClient(ClientId clientId, GateExecutionClientConfig config, TradingRuntimeServices services)
        : base(clientId, config, services, GateProductType.Delivery)
    {
    }

    /// <summary>
    /// Refuses the amendment, because the venue has nothing to send it to. A cancel-and-replace here would leave a
    /// dated position unguarded for the length of two requests without the caller having asked for that, so the
    /// caller is told instead and decides for itself.
    /// </summary>
    public override Task ModifyOrderAsync(ModifyOrder command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        GenerateOrderModifyRejected(
            Services.Cache.Order(command.ClientOrderId)?.StrategyId ?? command.StrategyId,
            command.MarketKey,
            command.ClientOrderId,
            command.VenueOrderId,
            "Gate's dated contracts cannot change an order once it is placed; cancel it and submit a new one",
            Clock.Timestamp);

        return Task.CompletedTask;
    }
}
