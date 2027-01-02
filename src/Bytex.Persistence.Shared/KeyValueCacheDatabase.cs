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
    private readonly Dictionary<AccountId, CalculatedSnapshot> _calculatedSnapshots = [];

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
        foreach (string id in _db.SetMembers(IndexKey("accounts")))
        {
            _db.KeyDelete(Key("account-balances", id));
        }

        foreach (string kind in new[] { "orders", "positions", "accounts", "instruments", "currencies", "runtimeModules", "general", "orderlists" })
        {
            foreach (string id in _db.SetMembers(IndexKey(kind)))
            {
                _db.KeyDelete(Key(kind, id));
            }

            _db.KeyDelete(IndexKey(kind));
        }

        _calculatedSnapshots.Clear();
        _log.LogInformation("Flushed stored state for {Prefix}", _prefix);
    }

    // ----- Currencies -----

    private IReadOnlyList<T> RecoverEntries<T>(string kind, Func<string, string, T> decode)
    {
        List<T> result = [];
        foreach (string id in _db.SetMembers(IndexKey(kind)))
        {
            // A transport failure is not a malformed row. Only isolate decoding after the read.
            if (Text(_db.StringGet(Key(kind, id))) is not { } json) { continue; }
            try
            {
                result.Add(decode(id, json));
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                _log.LogError(error, "Failed to rebuild {Kind} entry {EntryId} from the store", kind, id);
            }
        }
        return result;
    }

    public IReadOnlyList<Currency> LoadCurrencies() =>
        RecoverEntries<Currency>("currencies", (_, json) =>
        {
            var dto = JsonSerializer.Deserialize<CurrencyDto>(json, BytexJson.Options)
                ?? throw new InvalidDataException("Missing currency details.");
            return new Currency(dto.Code, dto.Precision, dto.IsoCode, dto.Name, dto.Type);
        });

    public void AddCurrency(Currency currency)
    {
        ArgumentNullException.ThrowIfNull(currency);
        Write(Key("currencies", currency.Code), JsonSerializer.Serialize(new CurrencyDto(currency.Code, currency.Precision, currency.IsoCode, currency.Name, currency.Type), BytexJson.Options));
        _db.SetAdd(IndexKey("currencies"), currency.Code);
    }

    // ----- Instruments -----

    public IReadOnlyList<Instrument> LoadInstruments() =>
        RecoverEntries<Instrument>("instruments", (_, json) => InstrumentJson.Deserialize(json));

    public void AddInstrument(Instrument instrument)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        Write(Key("instruments", instrument.Id.Value), InstrumentJson.Serialize(instrument));
        _db.SetAdd(IndexKey("instruments"), instrument.Id.Value);
    }

    // ----- Accounts -----

    private const string CalculatedBalancesKind = "account-balances";

    private sealed record CalculatedBalancesDto(long Version, int EventCount, IReadOnlyList<AccountBalance> Balances);

    private sealed record CalculatedSnapshot(long Version, int EventCount, AccountBalance[] Balances, byte[] RawBytes);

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
                _log.LogError(e, "Failed to rebuild {Kind} entry {EntryId} from the store: {Reason}", kind, id, e.Message);
            }
        }

        return result;
    }

    public IReadOnlyList<Account> LoadAccounts()
    {
        List<Account> result = [];
        foreach (string id in _db.SetMembers(IndexKey("accounts")))
        {
            IReadOnlyList<string> events = _db.ListRange(Key("accounts", id));
            byte[]? snapshotBytes = _db.StringGet(Key(CalculatedBalancesKind, id));
            try
            {
                if (events.Count == 0) { continue; }
                CalculatedBalancesDto? snapshot = snapshotBytes is null
                    ? null
                    : JsonSerializer.Deserialize<CalculatedBalancesDto>(snapshotBytes, BytexJson.Options)
                        ?? throw new InvalidDataException("Missing calculated account balances.");
                bool calculated = snapshot is not null;
                Account? account = null;
                foreach (string json in events)
                {
                    AccountState state = EventSerializer.DeserializeAccountState(json)
                        ?? throw new InvalidDataException("Missing or invalid account state.");
                    if (account is null)
                    {
                        account = state.AccountType == AccountType.Margin ? new MarginAccount(state, calculated) : new CashAccount(state, calculated);
                    }
                    else
                    {
                        account.Apply(state);
                    }
                }

                if (snapshot is not null && account is not null)
                {
                    if (snapshot.Balances is null)
                    {
                        throw new InvalidDataException("Missing calculated account balances.");
                    }

                    // Keep a newer venue report if a crash occurred between appending it and updating the snapshot.
                    if (snapshot.EventCount >= account.EventCount)
                    {
                        account.UpdateBalances(snapshot.Balances);
                    }

                    AccountBalance[] sorted = [.. snapshot.Balances.OrderBy(static b => b.Currency.Code, StringComparer.Ordinal)];
                    _calculatedSnapshots[account.Id] = new CalculatedSnapshot(snapshot.Version, snapshot.EventCount, sorted, snapshotBytes!);
                }

                if (account is not null) { result.Add(account); }
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                _log.LogError(e, "Failed to rebuild {Kind} entry {EntryId} from the store: {Reason}", "accounts", id, e.Message);
            }
        }

        return result;
    }

    // Store local debits and holds outside the append-only venue report stream and guard
    // replacements with compare-and-set so stale snapshots at the same event count cannot win.
    private void SaveCalculatedBalances(Account account)
    {
        string snapshotKey = Key(CalculatedBalancesKind, account.Id.Value);
        AccountBalance[] balances = [.. account.Balances.Values.OrderBy(static b => b.Currency.Code, StringComparer.Ordinal)];
        _calculatedSnapshots.TryGetValue(account.Id, out CalculatedSnapshot? prior);
        if (prior is not null && prior.EventCount == account.EventCount && prior.Balances.SequenceEqual(balances))
        {
            return;
        }

        long version = (prior?.Version ?? 0) + 1;
        byte[] nextBytes = JsonSerializer.SerializeToUtf8Bytes(
            new CalculatedBalancesDto(version, account.EventCount, balances),
            BytexJson.Options);
        if (!_db.TryReplaceString(snapshotKey, prior?.RawBytes, nextBytes))
        {
            throw new InvalidOperationException($"The saved calculated balances for '{account.Id}' changed concurrently.");
        }

        _calculatedSnapshots[account.Id] = new CalculatedSnapshot(version, account.EventCount, balances, nextBytes);
    }

    public void AddAccount(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        string key = Key("accounts", account.Id.Value);
        _db.ReplaceList(key, checked((int)_db.ListLength(key)), account.Events.Select(EventSerializer.Serialize).ToArray());
        if (account.Calculated)
        {
            SaveCalculatedBalances(account);
        }

        _db.SetAdd(IndexKey("accounts"), account.Id.Value);
    }

    public void UpdateAccount(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        AppendChanges(Key("accounts", account.Id.Value), account.Events);
        if (account.Calculated)
        {
            SaveCalculatedBalances(account);
        }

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
            if (list.Count == 0 || list[0] is not OrderInitialized)
            {
                throw new InvalidDataException("The saved order history must begin with OrderInitialized.");
            }
            return OrderUnpacker.FromEvents(list);
        });

    public void AddOrder(Order order)
    {
        ArgumentNullException.ThrowIfNull(order);
        string key = Key("orders", order.ClientOrderId.Value);
        _db.ReplaceList(key, checked((int)_db.ListLength(key)), order.Events.Select(EventSerializer.Serialize).ToArray());

        _db.SetAdd(IndexKey("orders"), order.ClientOrderId.Value);
    }

    public void UpdateOrder(Order order)
    {
        ArgumentNullException.ThrowIfNull(order);
        AppendChanges(Key("orders", order.ClientOrderId.Value), order.Events);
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
        _db.ReplaceList(key, checked((int)_db.ListLength(key)), position.Events.Select(EventSerializer.Serialize).ToArray());

        _db.SetAdd(IndexKey("positions"), position.Id.Value);
    }

    public void UpdatePosition(Position position)
    {
        ArgumentNullException.ThrowIfNull(position);
        AppendChanges(Key("positions", position.Id.Value), position.Events);
        _db.SetAdd(IndexKey("positions"), position.Id.Value);
    }

    private void AppendChanges(string key, IReadOnlyList<Event> events)
    {
        // A shared final event says nothing about the identity or shape of the preceding history.
        IReadOnlyList<string> stored = _db.ListRange(key);
        string[] canonical = [.. events.Select(EventSerializer.Serialize)];
        if (stored.Count > canonical.Length || !stored.SequenceEqual(canonical.Take(stored.Count), StringComparer.Ordinal))
        {
            // An identical duplicate (e.g. a retransmitted fill) can be removed only when
            // all other saved events agree in order with the replay.
            HashSet<string> seen = new(StringComparer.Ordinal);
            int next = 0;
            foreach (string item in stored)
            {
                if (next < canonical.Length && item == canonical[next])
                {
                    seen.Add(item);
                    next++;
                }
                else if (!seen.Contains(item))
                {
                    throw new InvalidDataException($"Saved events disagree with the replay for '{key}'.");
                }
            }

            _db.ReplaceList(key, stored.Count, canonical);
            return;
        }

        for (int i = stored.Count; i < canonical.Length; i++)
        {
            _db.ListRightPush(key, canonical[i]);
        }
    }

    // ----- Order lists -----

    public IReadOnlyList<OrderList> LoadOrderLists(IReadOnlyDictionary<ClientOrderId, Order> orders)
    {
        ArgumentNullException.ThrowIfNull(orders);
        return RecoverEntries<OrderList>("orderlists", (id, json) =>
        {
            if (JsonSerializer.Deserialize<OrderListDto>(json, BytexJson.Options) is not { OrderIds.Count: > 0 } dto)
            {
                throw new InvalidDataException("Missing order-list details.");
            }

            List<Order> members = new(dto.OrderIds.Count);
            foreach (string orderId in dto.OrderIds)
            {
                if (!orders.TryGetValue(new ClientOrderId(orderId), out Order? order))
                {
                    throw new InvalidDataException($"Cannot rebuild order list {id}: order {orderId} is not loaded.");
                }

                members.Add(order);
            }

            return new OrderList(new OrderListId(dto.Id), members);
        });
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
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeModuleId.Value, nameof(runtimeModuleId));
        IReadOnlyDictionary<string, byte[]> entries = _db.HashGetAll(Key("runtimeModules", runtimeModuleId.Value));
        return entries.Count == 0 ? null : new Dictionary<string, byte[]>(entries, StringComparer.Ordinal);
    }

    public void SaveRuntimeModuleState(RuntimeModuleId runtimeModuleId, IDictionary<string, byte[]> state)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeModuleId.Value, nameof(runtimeModuleId));
        ArgumentNullException.ThrowIfNull(state);
        Dictionary<string, byte[]> snapshot = new(StringComparer.Ordinal);
        foreach ((string name, byte[] value) in state)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(value);
            snapshot.Add(name, value.ToArray());
        }

        string key = Key("runtimeModules", runtimeModuleId.Value);
        if (snapshot.Count == 0)
        {
            _db.KeyDelete(key);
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
