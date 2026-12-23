using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Order = Bytex.Core.Model.Orders.Order;

namespace Bytex.Persistence.Shared;

/// <summary>
/// Engine state in a key/value store: orders and positions as event streams, accounts as ordered state changes,
/// instruments and currencies as JSON, plus runtimeModule state and general key/value entries.
///
/// <para>
/// <b>This is the whole store, and none of it is a database.</b> It reads and writes through
/// <see cref="IKeyValueStore"/> so what decides whether a resumed node is the node that
/// stopped lives here once: the key layout, the indexes that make a reload possible at all, and the rebuilding of
/// orders from their events and of order lists from ids. A backend supplies the key operations and nothing else.
/// </para>
///
/// <para>
/// It belonged to one backend until a second was asked for. Copying it would have been the cheaper hour and the
/// wrong one: an order-list rebuild that is right in one copy and stale in the other is a bracket missing a leg on
/// exactly one of the two stores, which no test would think to compare. It is compiled into each persistence
/// library rather than published as a library of its own, so a deployment that wants nothing to do with one
/// backend does not acquire its client in order to get this.
/// </para>
///
/// <para>
/// Every key is prefixed with the moduleHost the node runs as, so two nodes can share one database without either
/// loading or flushing the other's rows. The backend honours that by construction rather than by remembering it.
/// </para>
/// </summary>
internal sealed class KeyValueCacheDatabase : ICacheDatabase
{
    private readonly IKeyValueStore _db;
    private readonly ILogger _log;
    private readonly string _prefix;

    /// <param name="store">The backing key/value store.</param>
    /// <param name="prefix">Everything this node writes lives under it, and it carries the moduleHost id.</param>
    /// <param name="log">The backend's own logger, so a message says which store answered.</param>
    public KeyValueCacheDatabase(IKeyValueStore store, string prefix, ILogger log)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        _db = store ?? throw new ArgumentNullException(nameof(store));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _prefix = prefix;
    }

    private string Key(string kind, string id) => $"{_prefix}:{kind}:{id}";

    private string IndexKey(string kind) => $"{_prefix}:index:{kind}";

    public void Flush()
    {
        foreach (string kind in new[] { "orders", "positions", "accounts", "instruments", "currencies", "runtimeModules", "general", "orderlists" })
        {
            foreach (string id in _db.SetMembers(IndexKey(kind)))
            {
                _db.KeyDelete(Key(kind, id));
            }

            _db.KeyDelete(IndexKey(kind));
        }

        _log.LogInformation("Flushed stored state for {Prefix}", _prefix);
    }

    // ----- Currencies -----

    public IReadOnlyList<Currency> LoadCurrencies()
    {
        List<Currency> result = new();
        foreach (string id in _db.SetMembers(IndexKey("currencies")))
        {
            string? json = Text(_db.StringGet(Key("currencies", id)));
            if (json is not null && JsonSerializer.Deserialize<CurrencyDto>(json, BytexJson.Options) is { } dto)
            {
                result.Add(new Currency(dto.Code, dto.Precision, dto.IsoCode, dto.Name, dto.Type));
            }
        }

        return result;
    }

    public void AddCurrency(Currency currency)
    {
        ArgumentNullException.ThrowIfNull(currency);
        Write(Key("currencies", currency.Code), JsonSerializer.Serialize(new CurrencyDto(currency.Code, currency.Precision, currency.IsoCode, currency.Name, currency.Type), BytexJson.Options));
        _db.SetAdd(IndexKey("currencies"), currency.Code);
    }

    // ----- Instruments -----

    public IReadOnlyList<Instrument> LoadInstruments()
    {
        List<Instrument> result = new();
        foreach (string id in _db.SetMembers(IndexKey("instruments")))
        {
            if (Text(_db.StringGet(Key("instruments", id))) is { } json)
            {
                result.Add(InstrumentJson.Deserialize(json));
            }
        }

        return result;
    }

    public void AddInstrument(Instrument instrument)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        Write(Key("instruments", instrument.Id.Value), InstrumentJson.Serialize(instrument));
        _db.SetAdd(IndexKey("instruments"), instrument.Id.Value);
    }

    // ----- Accounts -----

    // Never return a partially replayed entity or hide a database outage. Only decoding and
    // applying a single stored history can fail independently of the rest of the index.
    private IReadOnlyList<T> Recover<T>(string kind, Func<IReadOnlyList<string>, T?> replay) where T : class
    {
        List<T> result = [];
        foreach (string id in _db.SetMembers(IndexKey(kind)))
        {
            var events = _db.ListRange(Key(kind, id));
            try
            {
                if (replay(events) is { } entity) { result.Add(entity); }
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                _log.LogError(e, "Failed to rebuild {Kind} entry {EntryId} from the store", kind, id);
            }
        }

        return result;
    }

    public IReadOnlyList<Account> LoadAccounts() =>
        Recover<Account>("accounts", events =>
        {
            Account? account = null;
            foreach (string json in events)
            {
                AccountState state = EventSerializer.DeserializeAccountState(json)
                    ?? throw new InvalidDataException("Missing or invalid account state.");
                if (account is null)
                {
                    account = state.AccountType == AccountType.Margin ? new MarginAccount(state) : new CashAccount(state);
                }
                else
                {
                    account.Apply(state);
                }
            }

            return account;
        });

    public void AddAccount(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        string key = Key("accounts", account.Id.Value);
        _db.KeyDelete(key);
        foreach (AccountState state in account.Events)
        {
            _db.ListRightPush(key, EventSerializer.Serialize(state));
        }

        _db.SetAdd(IndexKey("accounts"), account.Id.Value);
    }

    public void UpdateAccount(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        AppendChanges(Key("accounts", account.Id.Value), account.Events, EventStreamKind.Account);
        _db.SetAdd(IndexKey("accounts"), account.Id.Value);
    }

    // ----- Orders -----

    public IReadOnlyList<Order> LoadOrders() =>
        Recover<Order>("orders", events =>
        {
            List<OrderEvent> list = [];
            foreach (string json in events)
            {
                list.Add(EventSerializer.DeserializeOrderEvent(json)
                    ?? throw new InvalidDataException("Missing or invalid order event."));
            }
            return list.Count > 0 && list[0] is OrderInitialized ? OrderUnpacker.FromEvents(list) : null;
        });

    public void AddOrder(Order order)
    {
        ArgumentNullException.ThrowIfNull(order);
        string key = Key("orders", order.ClientOrderId.Value);
        _db.KeyDelete(key);
        foreach (OrderEvent e in order.Events)
        {
            _db.ListRightPush(key, EventSerializer.Serialize(e));
        }

        _db.SetAdd(IndexKey("orders"), order.ClientOrderId.Value);
    }

    public void UpdateOrder(Order order)
    {
        ArgumentNullException.ThrowIfNull(order);
        AppendChanges(Key("orders", order.ClientOrderId.Value), order.Events, EventStreamKind.Order);
        _db.SetAdd(IndexKey("orders"), order.ClientOrderId.Value);
    }

    // ----- Positions -----

    public IReadOnlyList<Position> LoadPositions(IReadOnlyDictionary<MarketKey, Instrument> instruments)
    {
        ArgumentNullException.ThrowIfNull(instruments);
        return Recover<Position>("positions", events =>
        {
            Position? position = null;
            foreach (string json in events)
            {
                if (EventSerializer.DeserializeOrderEvent(json) is not OrderFilled fill)
                {
                    throw new InvalidDataException("Missing or invalid position fill.");
                }

                if (position is null)
                {
                    if (!instruments.TryGetValue(fill.MarketKey, out Instrument? instrument))
                    {
                        throw new InvalidDataException($"Missing instrument {fill.MarketKey}.");
                    }
                    position = new Position(instrument, fill);
                }
                else
                {
                    position.Apply(fill);
                }
            }

            return position;
        });
    }

    public void AddPosition(Position position)
    {
        ArgumentNullException.ThrowIfNull(position);
        string key = Key("positions", position.Id.Value);
        _db.KeyDelete(key);
        foreach (OrderFilled fill in position.Events)
        {
            _db.ListRightPush(key, EventSerializer.Serialize(fill));
        }

        _db.SetAdd(IndexKey("positions"), position.Id.Value);
    }

    public void UpdatePosition(Position position)
    {
        ArgumentNullException.ThrowIfNull(position);
        AppendChanges(Key("positions", position.Id.Value), position.Events, EventStreamKind.Position);
        _db.SetAdd(IndexKey("positions"), position.Id.Value);
    }

    private enum EventStreamKind { Account, Order, Position }

    private void AppendChanges(string key, IReadOnlyList<Event> events, EventStreamKind kind)
    {
        long count = _db.ListLength(key);
        if (count > 0 && (count > events.Count || _db.ListLast(key) != EventSerializer.Serialize(events[(int)count - 1])))
        {
            // A second copy of a fill can put the physical tail ahead of
            // replay, even when the next event makes the two counts equal.
            // Never replace a different or longer history with a stale one.
            IReadOnlyList<string> stored = _db.ListRange(key);
            string[] canonical = [.. events.Select(EventSerializer.Serialize)];
            HashSet<TradeId>? seenOrderTrades = kind == EventStreamKind.Order ? [] : null;
            HashSet<(ClientOrderId, TradeId)>? seenPositionExecutions = kind == EventStreamKind.Position ? [] : null;
            int next = 0;
            foreach (string item in stored)
            {
                if (next < canonical.Length && item == canonical[next])
                {
                    if (events[next] is OrderFilled fill)
                    {
                        seenOrderTrades?.Add(fill.TradeId);
                        seenPositionExecutions?.Add((fill.ClientOrderId, fill.TradeId));
                    }

                    next++;
                }
                else if (IsReplayedDuplicateFill(item, kind, seenOrderTrades, seenPositionExecutions))
                {
                    continue;
                }
                else
                {
                    throw new InvalidDataException($"Saved events disagree with the replay for '{key}'.");
                }
            }

            _db.ReplaceList(key, stored.Count, canonical);
            return;
        }

        for (int i = (int)count; i < events.Count; i++)
        {
            _db.ListRightPush(key, EventSerializer.Serialize(events[i]));
        }
    }

    private static bool IsReplayedDuplicateFill(
        string json,
        EventStreamKind kind,
        HashSet<TradeId>? seenOrderTrades,
        HashSet<(ClientOrderId, TradeId)>? seenPositionExecutions)
    {
        if (kind == EventStreamKind.Account)
        {
            return false;
        }

        if (EventSerializer.DeserializeOrderEvent(json) is not OrderFilled fill)
        {
            return false;
        }

        return kind switch
        {
            EventStreamKind.Order => seenOrderTrades!.Contains(fill.TradeId),
            EventStreamKind.Position => seenPositionExecutions!.Contains((fill.ClientOrderId, fill.TradeId)),
            _ => false,
        };
    }

    // ----- Order lists -----

    public IReadOnlyList<OrderList> LoadOrderLists(IReadOnlyDictionary<ClientOrderId, Order> orders)
    {
        ArgumentNullException.ThrowIfNull(orders);
        List<OrderList> result = new();
        foreach (string id in _db.SetMembers(IndexKey("orderlists")))
        {
            if (Text(_db.StringGet(Key("orderlists", id))) is not { } json
                || JsonSerializer.Deserialize<OrderListDto>(json, BytexJson.Options) is not { } dto)
            {
                continue;
            }

            List<Order> members = new(dto.OrderIds.Count);
            foreach (string orderId in dto.OrderIds)
            {
                if (!orders.TryGetValue(new ClientOrderId(orderId), out Order? order))
                {
                    _log.LogWarning("Cannot rebuild order list {OrderListId}: order {ClientOrderId} is not loaded", id, orderId);
                    members.Clear();
                    break;
                }

                members.Add(order);
            }

            if (members.Count > 0)
            {
                result.Add(new OrderList(new OrderListId(dto.Id), members));
            }
        }

        return result;
    }

    public void AddOrderList(OrderList list)
    {
        ArgumentNullException.ThrowIfNull(list);

        // The ids, not the orders. The orders are stored once, under their own keys, and a list holding a second copy
        // of them would hand back orders that stopped agreeing with the cache's the first time one was filled.
        Write(
            Key("orderlists", list.Id.Value),
            JsonSerializer.Serialize(new OrderListDto(list.Id.Value, [.. list.Orders.Select(o => o.ClientOrderId.Value)]), BytexJson.Options));
        _db.SetAdd(IndexKey("orderlists"), list.Id.Value);
    }

    // ----- RuntimeModule state and general -----

    public IDictionary<string, byte[]>? LoadRuntimeModuleState(RuntimeModuleId runtimeModuleId)
    {
        IReadOnlyDictionary<string, byte[]> entries = _db.HashGetAll(Key("runtimeModules", runtimeModuleId.Value));
        return entries.Count == 0 ? null : new Dictionary<string, byte[]>(entries, StringComparer.Ordinal);
    }

    public void SaveRuntimeModuleState(RuntimeModuleId runtimeModuleId, IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Dictionary<string, byte[]> snapshot = new(StringComparer.Ordinal);
        foreach ((string name, byte[] value) in state)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(value);
            snapshot.Add(name, value.ToArray());
        }

        string key = Key("runtimeModules", runtimeModuleId.Value);
        _db.KeyDelete(key);
        if (snapshot.Count == 0)
        {
            _db.SetRemove(IndexKey("runtimeModules"), runtimeModuleId.Value);
            return;
        }

        _db.HashSet(key, snapshot);
        _db.SetAdd(IndexKey("runtimeModules"), runtimeModuleId.Value);
    }

    public void Add(string key, byte[] value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        _db.StringSet(Key("general", key), value);
        _db.SetAdd(IndexKey("general"), key);
    }

    public byte[]? Get(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return _db.StringGet(Key("general", key));
    }

    private void Write(string key, string json) => _db.StringSet(key, Encoding.UTF8.GetBytes(json));

    private static string? Text(byte[]? value) => value is null ? null : Encoding.UTF8.GetString(value);

    private sealed record CurrencyDto(string Code, byte Precision, ushort IsoCode, string Name, CurrencyType Type);

    private sealed record OrderListDto(string Id, IReadOnlyList<string> OrderIds);
}
