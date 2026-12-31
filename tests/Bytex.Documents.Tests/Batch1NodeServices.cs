using System.Text.Json;
using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Portfolios;
using Bytex.Core.Timing;
using Bytex.Core.Trading;
using Bytex.Documents.Annotations;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Microsoft.Extensions.Logging;

namespace Bytex.Documents.Tests;

// Keeps the real cache and evaluator, while allowing a venue to answer an amendment during dispatch.
internal sealed class Batch1NodeServices(NodeHarness h) : IPositionStrategyServices
{
    internal Action<Order>? WhenModified { get; set; }
    internal List<(Order Order, PositionId Position)> Routed { get; } = [];

    public IClock Clock => h.Clock;
    public ICache Cache => h.Cache;
    public IPortfolio Portfolio => h.Portfolio;
    public ILogger Log => h.Log;
    public StrategyId StrategyId => h.StrategyId;
    public OrderFactory OrderFactory => h.OrderFactory;
    public TradingEnvironment Environment => h.Environment;
    public IReadOnlyList<Annotation> Annotations => h.Annotations;

    public void SubmitOrder(Order order) => h.SubmitOrder(order);

    public void SubmitOrder(Order order, PositionId positionId)
    {
        Routed.Add((order, positionId));
        h.SubmitOrder(order);
    }

    public void SubmitOrderList(OrderList list) => h.SubmitOrderList(list);
    public void CancelOrder(Order order) => h.CancelOrder(order);
    public void CancelAllOrders(MarketKey marketKey) => h.CancelAllOrders(marketKey);
    public void CloseAllPositions(MarketKey marketKey) => h.CloseAllPositions(marketKey);
    public void ClosePosition(Position position) => h.ClosePosition(position);
    public void ModifyOrder(Order order, Quantity? quantity = null, Price? price = null, Price? triggerPrice = null)
    {
        h.ModifyOrder(order, quantity, price, triggerPrice);
        WhenModified?.Invoke(order);
    }

    public void PublishSignal(string name, decimal value) => h.PublishSignal(name, value);
    public void Emit(string nodeId, string kind, string message, IReadOnlyDictionary<string, string>? values = null) =>
        h.Emit(nodeId, kind, message, values);
    public void RequestStop(string reason) => h.RequestStop(reason);

    public INodeEvaluator Create(string type, object? settings = null)
    {
        var descriptor = NodeCatalog.Default.Find(type)!;
        NodeDef def = new() { Id = "probe", Type = type, Params = JsonSerializer.SerializeToElement(settings) };
        return descriptor.Factory!(new NodeBuildContext(Fixtures.Example("ema-cross"), def, descriptor,
            new NodeParams(def.Params, new Dictionary<string, decimal>()), h.Market, h.Market.Id,
            Fixtures.MinuteBars(h.Market), new HashSet<string>(), this));
    }

    internal static void Accept(NodeHarness h, Order order)
    {
        order.Apply(new OrderAccepted(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
            new VenueOrderId("ack-" + order.ClientOrderId.Value), new AccountId("SIM-001"), Guid.NewGuid(), default, default));
        h.Store.UpdateOrder(order);
    }
}
