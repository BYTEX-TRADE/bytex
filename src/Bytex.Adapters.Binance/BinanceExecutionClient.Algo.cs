using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;

namespace Bytex.Adapters.Binance;

public sealed partial class BinanceExecutionClient
{
    // Conditional orders have their own numeric ID namespace. Only the matching
    // engine child carries a regular order ID, usable for trades and /order.
    private const string AlgoPrefix = "algo:";
    private string AlgoPath => _http.Prefix + "/algoOrder";
    private static bool IsAlgoId(VenueOrderId? id) => id?.Value.StartsWith(AlgoPrefix, StringComparison.Ordinal) == true;
    private static VenueOrderId AlgoId(long number) => new(AlgoPrefix + number.ToString(CultureInfo.InvariantCulture));
    private static bool Conditional(Order? order) =>
        order?.Type is OrderType.StopMarket or OrderType.StopLimit or OrderType.MarketIfTouched
            or OrderType.LimitIfTouched or OrderType.TrailingStopMarket;

    private static VenueOrderId? ActualOrderId(JsonElement row, string key) =>
        row.TryGetProperty(key, out var field)
        && long.TryParse(field.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out long id) && id > 0
            ? new VenueOrderId(id.ToString(CultureInfo.InvariantCulture)) : null;

    private VenueOrderId? TriggeredChild(MarketKey key, ClientOrderId? client)
    {
        if (!_futures || client is not { } local || Services.Cache.Order(local) is not { } order
            || order.MarketKey != key || !Conditional(order)) { return null; }
        lock (_replaceGate)
        {
            if (_history.TryGetValue(order, out var saved) && saved.Child.HasValue) { return saved.Child; }
        }
        // After a restart the order events are available even if the previous
        // stream's in-memory association is gone.
        return order.Events.OfType<OrderTriggered>().LastOrDefault()?.VenueOrderId;
    }

    private Dictionary<string, string>? AlgoIdentity(MarketKey key, ClientOrderId? client, VenueOrderId? id)
    {
        if (!_futures) { return null; }
        if (IsAlgoId(id)) { return new() { ["algoId"] = id!.Value.Value[AlgoPrefix.Length..] }; }
        if (client is not { } local || Services.Cache.Order(local) is not { } order
            || order.MarketKey != key || !Conditional(order) || TriggeredChild(key, client).HasValue) { return null; }
        if (id is { } known) { return new() { ["algoId"] = known.Value }; }
        return new() { ["clientAlgoId"] = VenueOid(local) };
    }

    private void HandleAlgoUpdate(JsonElement row, UnixNanos time)
    {
        if (row.StrOpt("caid") is not { Length: > 0 } client
            || OrderPlacedHere(EngineId(client).Value, null) is not { } order || order.IsClosed || !Conditional(order)
            || row.StrOpt("s") != BinanceVenue.ToRawSymbol(order.MarketKey)) { return; }
        VenueOrderId parent = AlgoId(row.Long("aid"));
        var history = _history.GetValue(order, static _ => new StreamHistory());
        string status = row.Str("X");
        lock (_replaceGate)
        {
            if (history.Terminals.Contains(parent) || history.Child.HasValue
                || order.VenueOrderId is { } known && known != parent || history.Parent is { } old && old != parent) { return; }
            bool first = !history.Parent.HasValue;
            history.Parent = parent;
            switch (status)
            {
                case "NEW" or "TRIGGERING" when first && order.Status is OrderStatus.Submitted or OrderStatus.Initialized:
                    break;
                case "CANCELED" or "EXPIRED" or "REJECTED":
                    history.Terminals.Add(parent);
                    break;
                case "TRIGGERED" or "FINISHED" when ActualOrderId(row, "ai") is { } child:
                    history.Child = child;
                    break;
                default:
                    return;
            }
        }

        var strategy = order.StrategyId;
        var market = order.MarketKey;
        var local = order.ClientOrderId;
        switch (status)
        {
            case "NEW" or "TRIGGERING":
                GenerateOrderAccepted(strategy, market, local, parent, time);
                break;
            case "CANCELED":
                GenerateOrderCanceled(strategy, market, local, parent, time);
                break;
            case "EXPIRED":
                GenerateOrderExpired(strategy, market, local, parent, time);
                break;
            case "REJECTED":
                GenerateOrderRejected(strategy, market, local, row.StrOpt("rm") ?? "Binance rejected the conditional order.", time);
                break;
            case "TRIGGERED" or "FINISHED":
                // FINISHED can mean either a fill or a cancellation. Only the
                // child trade stream or an actual order query can distinguish them.
                GenerateOrderTriggered(strategy, market, local, history.Child, time);
                break;
        }
    }

    private async Task<OrderStatusReport?> ReadAlgoAsync(JsonElement row, CancellationToken ct)
    {
        if (row.StrOpt("algoType") is { } family && family != "CONDITIONAL") { return null; }
        MarketKey key = BinanceVenue.ToMarketKey(row.Str("symbol"), _config.AccountType);
        var instrument = _instruments.Find(key) ?? Services.Cache.Instrument(key);
        if (instrument is null) { return null; }
        var type = MapOrderType(row.Str("orderType"), true);
        ClientOrderId? client = row.StrOpt("clientAlgoId") is { Length: > 0 } value ? EngineId(value) : null;
        string status = row.Str("algoStatus");
        if (ActualOrderId(row, "actualOrderId") is { } child)
        {
            var query = new Dictionary<string, string> { ["symbol"] = row.Str("symbol"), ["orderId"] = child.Value };
            using var doc = await _http.GetSignedAsync(OrderPath, query, BinanceVenue.Weights.Order, ct).ConfigureAwait(false);
            if (ParseOrderReport(doc.RootElement) is not { } actual || actual.MarketKey != key || actual.VenueOrderId != child)
            {
                throw new InvalidDataException("Binance returned a different conditional child order.");
            }
            return actual with { ClientOrderId = client, OrderType = type };
        }
        var state = status switch
        {
            "NEW" or "TRIGGERING" => OrderStatus.Accepted,
            "CANCELED" => OrderStatus.Canceled,
            "EXPIRED" => OrderStatus.Expired,
            "REJECTED" => OrderStatus.Rejected,
            _ => throw new InvalidDataException($"Binance conditional order has no verifiable child for status {status}."),
        };
        decimal Optional(string name) => row.TryGetProperty(name, out var field) && field.ToString().Length != 0 ? row.DecAny(name) : 0m;
        decimal price = Optional("price");
        decimal trigger = Optional("triggerPrice");
        decimal callback = type == OrderType.TrailingStopMarket ? Optional("callbackRate") : 0m;
        var created = row.Ms("createTime");
        var tif = MapTif(row.StrOpt("timeInForce"));
        return new OrderStatusReport(AccountId, key, client, AlgoId(row.Long("algoId")),
            row.Str("side") == "BUY" ? OrderSide.Buy : OrderSide.Sell, type, tif, state,
            instrument.MakeQuantity(row.DecAny("quantity")), instrument.MakeQuantity(0m),
            created, row.Has("updateTime") ? row.Ms("updateTime") : created, Clock.Timestamp, Guid.NewGuid(),
            price > 0m ? instrument.MakePrice(price) : null, trigger > 0m ? instrument.MakePrice(trigger) : null,
            row.StrOpt("workingType") switch { "MARK_PRICE" => TriggerType.MarkPrice, "CONTRACT_PRICE" => TriggerType.LastPrice, _ => TriggerType.Default },
            callback > 0m ? callback * Scales.BasisPointsPerPercent : null,
            callback > 0m ? TrailingOffsetType.BasisPoints : TrailingOffsetType.Price,
            null, null, row.StrOpt("timeInForce") == "GTX", row.Bool("reduceOnly"),
            ExpireTime: tif == TimeInForce.Gtd && Optional("goodTillDate") > 0m ? row.Ms("goodTillDate") : null);
    }
}
