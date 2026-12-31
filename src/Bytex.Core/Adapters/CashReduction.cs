using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Core.Adapters;

/// <summary>
/// Cash spot venues have no reduction flag. Before a reduce-only order is sent as an ordinary sell, this verifies
/// that its base quantity can only draw on the strategy's remaining long position.
/// </summary>
internal static class CashReduction
{
    public static string? Error(ICache cache, AccountId accountId, Order order, PositionId? target, decimal amount, string venue)
    {
        if (!order.IsSell || order.IsQuoteQuantity || amount <= 0m)
        {
            return $"{venue} cash reductions require a positive base-quantity sell.";
        }

        target ??= cache.PositionIdFor(order.ClientOrderId) ?? order.PositionId;
        var holdings = cache.PositionsOpen(marketKey: order.MarketKey, strategyId: order.StrategyId)
            .Where(p => p.AccountId == accountId && p.ModuleHostId == order.ModuleHostId && (target is null || p.Id == target))
            .Take(2).ToArray();
        if (holdings is not [var holding] || holding.SignedQuantity < amount)
        {
            return $"{venue} cash reduction requires a matching long position covering the requested size.";
        }

        // Position already accounts for fees paid in the base currency. An order awaiting
        // cancellation can still fill and can also appear in both cache indexes.
        decimal spare = holding.SignedQuantity - amount;
        var working = cache.OrdersOpen(marketKey: order.MarketKey, strategyId: order.StrategyId, side: OrderSide.Sell);
        var pending = cache.OrdersInflight(marketKey: order.MarketKey, strategyId: order.StrategyId, side: OrderSide.Sell);
        foreach (var other in working.Concat(pending).DistinctBy(o => o.ClientOrderId))
        {
            if (other.ClientOrderId == order.ClientOrderId || other.AccountId is { } account && account != accountId ||
                cache.PositionIdFor(other.ClientOrderId) is { } id && id != holding.Id)
            {
                continue;
            }

            // An amendment can increase the outstanding sale before the cache learns its new size.
            if (other.Status == OrderStatus.PendingUpdate)
            {
                return $"Wait for the pending {venue} cash sell amendment before reducing the position.";
            }

            if (other.IsQuoteQuantity || other.LeavesQuantity.Value > spare)
            {
                return $"Other {venue} cash sells already reserve the requested position size.";
            }
            spare -= other.LeavesQuantity.Value;
        }

        return null;
    }
}
