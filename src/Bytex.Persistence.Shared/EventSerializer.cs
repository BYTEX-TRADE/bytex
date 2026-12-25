using System.Text.Json;
using System.Text.Json.Serialization;
using Bytex.Core.Model.Events;
using Bytex.Core.Serialization;

namespace Bytex.Persistence.Shared;

/// <summary>
/// Serializes order and account events with a type discriminator so they can be replayed.
///
/// <para>
/// Internal, and compiled into each persistence library: one public type of the same name in two assemblies is a
/// collision for anybody referencing both. The published <c>Bytex.Persistence.Redis.EventSerializer</c> stays
/// where it has always been and forwards here, so nothing that shipped moves.
/// </para>
/// </summary>
internal static class EventSerializer
{
    private static readonly JsonSerializerOptions Options = new(BytexJson.Options) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private static readonly Dictionary<string, Type> OrderEventTypes = new(StringComparer.Ordinal)
    {
        [nameof(OrderInitialized)] = typeof(OrderInitialized),
        [nameof(OrderDenied)] = typeof(OrderDenied),
        [nameof(OrderEmulated)] = typeof(OrderEmulated),
        [nameof(OrderReleased)] = typeof(OrderReleased),
        [nameof(OrderSubmitted)] = typeof(OrderSubmitted),
        [nameof(OrderAccepted)] = typeof(OrderAccepted),
        [nameof(OrderRejected)] = typeof(OrderRejected),
        [nameof(OrderCanceled)] = typeof(OrderCanceled),
        [nameof(OrderExpired)] = typeof(OrderExpired),
        [nameof(OrderTriggered)] = typeof(OrderTriggered),
        [nameof(OrderPendingUpdate)] = typeof(OrderPendingUpdate),
        [nameof(OrderPendingCancel)] = typeof(OrderPendingCancel),
        [nameof(OrderModifyRejected)] = typeof(OrderModifyRejected),
        [nameof(OrderCancelRejected)] = typeof(OrderCancelRejected),
        [nameof(OrderUpdated)] = typeof(OrderUpdated),
        [nameof(OrderFilled)] = typeof(OrderFilled),
    };

    public static string Serialize(Event e)
    {
        ArgumentNullException.ThrowIfNull(e);
        Envelope envelope = new(e.GetType().Name, JsonSerializer.SerializeToElement(e, e.GetType(), Options));
        return JsonSerializer.Serialize(envelope, Options);
    }

    public static OrderEvent? DeserializeOrderEvent(string json)
    {
        Envelope? envelope = JsonSerializer.Deserialize<Envelope>(json, Options);
        if (envelope is not { Type: not null, Payload.ValueKind: JsonValueKind.Object }
            || !OrderEventTypes.TryGetValue(envelope.Type, out Type? type))
        {
            return null;
        }

        OrderEvent? decoded = (OrderEvent?)JsonSerializer.Deserialize(envelope.Payload.GetRawText(), type, Options);
        return decoded is not null && IsValidOrderEvent(decoded) ? decoded : null;
    }

    public static AccountState? DeserializeAccountState(string json)
    {
        Envelope? envelope = JsonSerializer.Deserialize<Envelope>(json, Options);
        if (envelope is not { Type: nameof(AccountState), Payload.ValueKind: JsonValueKind.Object })
        {
            return null;
        }

        AccountState? decoded = JsonSerializer.Deserialize<AccountState>(envelope.Payload.GetRawText(), Options);
        return decoded is not null && IsValidAccountState(decoded) ? decoded : null;
    }

    private static bool IsValidOrderEvent(OrderEvent e)
    {
        if (string.IsNullOrEmpty(e.ModuleHostId.Value)
            || string.IsNullOrEmpty(e.StrategyId.Value)
            || string.IsNullOrEmpty(e.MarketKey.Value)
            || string.IsNullOrEmpty(e.ClientOrderId.Value))
        {
            return false;
        }

        return e switch
        {
            OrderInitialized init => init.Options is not null
                && init.LinkedOrderIds is not null
                && init.Tags is not null
                && Enum.IsDefined(init.OrderSide)
                && Enum.IsDefined(init.OrderType)
                && Enum.IsDefined(init.TimeInForce)
                && Enum.IsDefined(init.Contingency),
            OrderFilled fill => !string.IsNullOrEmpty(fill.TradeId.Value)
                && fill.Currency is not null
                && fill.Commission.Currency is not null
                && Enum.IsDefined(fill.OrderSide)
                && Enum.IsDefined(fill.OrderType)
                && Enum.IsDefined(fill.LiquiditySide),
            OrderDenied denied => denied.Reason is not null,
            OrderRejected rejected => rejected.Reason is not null,
            OrderModifyRejected modRej => modRej.Reason is not null,
            OrderCancelRejected cancelRej => cancelRej.Reason is not null,
            _ => true,
        };
    }

    private static bool IsValidAccountState(AccountState state) =>
        !string.IsNullOrEmpty(state.AccountId.Value)
        && Enum.IsDefined(state.AccountType)
        && state.Balances is not null
        && state.Margins is not null
        && state.Info is not null
        && state.Balances.All(b => b is not null && b.Total.Currency is not null && b.Locked.Currency is not null && b.Free.Currency is not null)
        && state.Margins.All(m => m is not null && m.Initial.Currency is not null && m.Maintenance.Currency is not null && !string.IsNullOrEmpty(m.MarketKey.Value));

    private sealed record Envelope(string Type, JsonElement Payload);
}
