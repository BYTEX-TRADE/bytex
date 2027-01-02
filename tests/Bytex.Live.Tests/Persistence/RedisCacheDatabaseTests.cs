using System.Text;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Timing;
using Bytex.Core.Trading;
using Bytex.Live.Tests.Support;
using Bytex.Persistence.Redis;

namespace Bytex.Live.Tests.Persistence;

// Why: this is what a node's state looks like after a restart. The store keeps orders and positions as their event
// streams, accounts as their states, instruments and currencies as JSON, and rebuilds all of it from what is on the
// server - so what matters is the key each entity lands under, the index that finds it again, that an update appends
// only what is new, and that the rebuilt order is the order that was saved. A server is not needed to check any of
// that, and is the only part of the picture that is not this engine's code.
public sealed partial class RedisCacheDatabaseTests
{

    private static readonly RedisCacheConfig _config = new() { ModuleHostId = "TESTER-001" };

    private static (RedisCacheDatabase Db, MemoryRedisStore Store) New(RedisCacheConfig? config = null)
    {
        MemoryRedisStore store = new();
        return (new RedisCacheDatabase(config ?? _config, store), store);
    }

    private static readonly ModuleHostId _moduleHost = new("TESTER-001");
    private static readonly StrategyId _strategy = new("EmaCross-001");
    private static readonly AccountId _account = new("SIM-001");
    private static readonly VenueOrderId _venueOrderId = new("V-1");
    private static readonly UnixNanos _ts = UnixNanos.FromSeconds(1_700_000_000);

    private static Instrument Instrument() => TestInstruments.BtcUsdt("SIM");

    private static MarketOrder Submitted(Instrument instrument, string? clientOrderId = null)
    {
        OrderFactory factory = new(_moduleHost, _strategy, new TestClock(_ts));
        MarketOrder order = factory.Market(instrument.Id, OrderSide.Buy, instrument.MakeQuantity(0.5m), clientOrderId: clientOrderId is null ? null : new ClientOrderId(clientOrderId));
        order.Apply(new OrderSubmitted(_moduleHost, _strategy, instrument.Id, order.ClientOrderId, _account, Guid.NewGuid(), _ts, _ts));
        return order;
    }

    private static MarketOrder FilledOrder(Instrument instrument)
    {
        MarketOrder order = Submitted(instrument);
        order.Apply(new OrderAccepted(_moduleHost, _strategy, instrument.Id, order.ClientOrderId, _venueOrderId, _account, Guid.NewGuid(), _ts, _ts));
        order.Apply(Fill(instrument, order));
        return order;
    }

    private static OrderFilled Fill(Instrument instrument, Order order) =>
        new(_moduleHost, _strategy, instrument.Id, order.ClientOrderId, _venueOrderId, _account, new TradeId("T-1"), new PositionId("P-1"), OrderSide.Buy, OrderType.Market,
            instrument.MakeQuantity(0.5m), instrument.MakePrice(50_000m), Currencies.USDT, new Money(25m, Currencies.USDT), LiquiditySide.Taker, Guid.NewGuid(), _ts, _ts);

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"type\":null}")]
    [InlineData("{\"type\":\"OrderCanceled\"}")]
    [InlineData("{\"type\":\"AccountState\"}")]
    [InlineData("{\"type\":\"AccountState\",\"payload\":null}")]
    public void Incomplete_envelopes_do_not_decode(string json)
    {
        Assert.Null(EventSerializer.DeserializeOrderEvent(json));
        Assert.Null(EventSerializer.DeserializeAccountState(json));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    public void An_invalid_tail_never_restores_a_prefix_or_hides_healthy_entities(string bad)
    {
        (RedisCacheDatabase db, MemoryRedisStore store) = New();
        Instrument instrument = Instrument();
        Order order = FilledOrder(instrument);
        Position position = new(instrument, Fill(instrument, order));
        CashAccount account = new(new AccountState(_account, AccountType.Cash, Currencies.USDT, true,
            [AccountBalance.Unlocked(new Money(5m, Currencies.USDT))], [],
            new Dictionary<string, string>(), Guid.NewGuid(), _ts, _ts));

        db.AddAccount(account);
        db.AddOrder(order);
        db.AddPosition(position);
        foreach (var (kind, id) in new[] { ("accounts", account.Id.Value), ("orders", order.ClientOrderId.Value), ("positions", position.Id.Value) })
        {
            string key = $"bytex:TESTER-001:{kind}:!damaged";
            store.SetAdd($"bytex:TESTER-001:index:{kind}", "!damaged");
            store.Lists[key] = [.. store.Lists[$"bytex:TESTER-001:{kind}:{id}"], bad];
        }
        Assert.Equal(account.Id, Assert.Single(db.LoadAccounts()).Id);
        Assert.Equal(order.ClientOrderId, Assert.Single(db.LoadOrders()).ClientOrderId);
        Assert.Equal(position.Id, Assert.Single(db.LoadPositions(new Dictionary<MarketKey, Instrument> { [instrument.Id] = instrument })).Id);
    }

    // ----- keys and indexes -----

    [Fact]
    public void Every_entity_is_stored_under_the_moduleHost_it_belongs_to_and_indexed_by_its_own_id()
    {
        (RedisCacheDatabase db, MemoryRedisStore store) = New();
        Instrument instrument = Instrument();

        Order order = FilledOrder(instrument);
        db.AddCurrency(Currencies.USDT);
        db.AddInstrument(instrument);
        db.AddOrder(order);

        Assert.Contains("bytex:TESTER-001:currencies:USDT", store.Keys);
        Assert.Contains("bytex:TESTER-001:instruments:bx-market:v2/SIM/BTCUSDT", store.Keys);
        Assert.Contains("bytex:TESTER-001:orders:" + order.ClientOrderId.Value, store.Keys);
        Assert.Equal(["USDT"], store.SetMembers("bytex:TESTER-001:index:currencies"));
        Assert.Equal(["bx-market:v2/SIM/BTCUSDT"], store.SetMembers("bytex:TESTER-001:index:instruments"));
        Assert.Equal([order.ClientOrderId.Value], store.SetMembers("bytex:TESTER-001:index:orders"));
    }

    [Fact]
    public void Two_traders_and_two_prefixes_never_read_each_others_state()
    {
        (RedisCacheDatabase mine, MemoryRedisStore store) = New();
        RedisCacheDatabase theirs = new(new RedisCacheConfig { ModuleHostId = "OTHER-001" }, store);
        RedisCacheDatabase elsewhere = new(new RedisCacheConfig { ModuleHostId = "TESTER-001", KeyPrefix = "staging" }, store);
        Instrument instrument = Instrument();

        mine.AddInstrument(instrument);

        Assert.Single(mine.LoadInstruments());
        Assert.Empty(theirs.LoadInstruments());
        Assert.Empty(elsewhere.LoadInstruments());
    }

    // ----- what comes back -----

    [Fact]
    public void A_currency_and_an_instrument_come_back_as_they_were_written()
    {
        (RedisCacheDatabase db, _) = New();
        Currency custom = new("XBT", 8, 0, "Test coin", CurrencyType.Crypto);
        Instrument instrument = Instrument();

        db.AddCurrency(custom);
        db.AddInstrument(instrument);

        Currency read = Assert.Single(db.LoadCurrencies());
        Assert.Equal("XBT", read.Code);
        Assert.Equal(8, read.Precision);
        Assert.Equal("Test coin", read.Name);
        Instrument back = Assert.Single(db.LoadInstruments());
        Assert.Equal(instrument.Id, back.Id);
        Assert.Equal(instrument.PriceIncrement, back.PriceIncrement);
        Assert.Equal(instrument.SizeIncrement, back.SizeIncrement);
    }

    [Fact]
    public void An_order_is_kept_as_its_event_stream_and_rebuilt_from_it()
    {
        (RedisCacheDatabase db, MemoryRedisStore store) = New();
        Instrument instrument = Instrument();
        Order order = FilledOrder(instrument);

        db.AddOrder(order);

        Assert.Equal(order.Events.Count, store.ListLength("bytex:TESTER-001:orders:" + order.ClientOrderId.Value));
        Order back = Assert.Single(db.LoadOrders());
        Assert.Equal(order.ClientOrderId, back.ClientOrderId);
        Assert.Equal(OrderStatus.Filled, back.Status);
        Assert.Equal(order.FilledQuantity, back.FilledQuantity);
        Assert.Equal(order.AvgPx, back.AvgPx);
        Assert.Equal(order.Events.Count, back.Events.Count);
    }

    [Fact]
    public void An_updated_order_appends_only_the_events_the_server_does_not_have()
    {
        (RedisCacheDatabase db, MemoryRedisStore store) = New();
        Instrument instrument = Instrument();
        MarketOrder order = Submitted(instrument);
        string key = "bytex:TESTER-001:orders:" + order.ClientOrderId.Value;
        db.AddOrder(order);
        long afterAdd = store.ListLength(key);

        order.Apply(new OrderAccepted(_moduleHost, _strategy, instrument.Id, order.ClientOrderId, _venueOrderId, _account, Guid.NewGuid(), _ts, _ts));
        db.UpdateOrder(order);
        db.UpdateOrder(order);

        Assert.Equal(afterAdd + 1, store.ListLength(key));
        Assert.Equal(OrderStatus.Accepted, Assert.Single(db.LoadOrders()).Status);
    }

    [Fact]
    public void A_position_is_rebuilt_from_its_fills_and_one_on_an_unknown_instrument_is_left_alone()
    {
        (RedisCacheDatabase db, _) = New();
        Instrument instrument = Instrument();
        Position position = new(instrument, Fill(instrument, Submitted(instrument)));

        db.AddPosition(position);

        Position back = Assert.Single(db.LoadPositions(new Dictionary<MarketKey, Instrument> { [instrument.Id] = instrument }));
        Assert.Equal(position.Id, back.Id);
        Assert.Equal(PositionSide.Long, back.Side);
        Assert.Equal(position.Quantity, back.Quantity);
        Assert.Equal(position.AvgPxOpen, back.AvgPxOpen);
        // Without the instrument there is no way to value it, so it is not invented.
        Assert.Empty(db.LoadPositions(new Dictionary<MarketKey, Instrument>()));
    }

    [Fact]
    public void An_account_comes_back_with_the_balances_of_its_latest_state()
    {
        (RedisCacheDatabase db, _) = New();
        AccountId id = new("SIM-001");
        AccountState first = new(id, AccountType.Cash, Currencies.USDT, true, [AccountBalance.Of(new Money(1_000m, Currencies.USDT), Money.Zero(Currencies.USDT))], [], new Dictionary<string, string>(), Guid.NewGuid(), _ts, _ts);
        AccountState second = first with { Balances = [AccountBalance.Of(new Money(900m, Currencies.USDT), new Money(100m, Currencies.USDT))], EventTime = _ts.AddNanos(1), EventId = Guid.NewGuid() };
        CashAccount account = new(first);
        account.Apply(second);

        db.AddAccount(account);

        Account back = Assert.Single(db.LoadAccounts());
        Assert.Equal(id, back.Id);
        Assert.Equal(900m, back.Balance(Currencies.USDT)!.Total.Amount);
        Assert.Equal(100m, back.Balance(Currencies.USDT)!.Locked.Amount);
    }

    [Theory]
    [InlineData(AccountType.Cash)]
    [InlineData(AccountType.Margin)]
    public void Calculated_account_reloads_local_balance_changes_without_inventing_venue_events(AccountType type)
    {
        (RedisCacheDatabase db, MemoryRedisStore store) = New();
        AccountState opening = new(_account, type, Currencies.USDT, false,
            [AccountBalance.Of(new Money(1_000m, Currencies.USDT), Money.Zero(Currencies.USDT))],
            [], new Dictionary<string, string>(), Guid.Parse("20100000-0000-0000-0000-000000000001"), _ts, _ts);
        Account account = type == AccountType.Margin
            ? new MarginAccount(opening, calculateAccountState: true)
            : new CashAccount(opening, calculateAccountState: true);
        db.AddAccount(account);

        // A fill changes locally calculated balances between account reports.
        string eventsKey = "bytex:TESTER-001:accounts:" + _account.Value;
        string snapshotKey = "bytex:TESTER-001:account-balances:" + _account.Value;
        List<string> eventsBeforeUpdate = store.Lists[eventsKey];
        account.UpdateBalance(AccountBalance.Of(new Money(750m, Currencies.USDT), new Money(50m, Currencies.USDT)));
        account.UpdateBalance(AccountBalance.Of(new Money(.005m, Currencies.BTC), Money.Zero(Currencies.BTC)));
        db.UpdateAccount(account);
        byte[] snapshotAfterChange = store.Strings[snapshotKey];
        db.UpdateAccount(account);

        // Normal updates keep the venue event stream append-only and skip unchanged snapshot retries.
        Assert.Same(eventsBeforeUpdate, store.Lists[eventsKey]);
        Assert.Same(snapshotAfterChange, store.Strings[snapshotKey]);

        var restarted = new RedisCacheDatabase(_config, store);
        Account restored = Assert.Single(restarted.LoadAccounts());
        Assert.Equal(account.GetType(), restored.GetType());
        Assert.Equal(750m, restored.BalanceTotal(Currencies.USDT)!.Value.Amount);
        Assert.Equal(700m, restored.BalanceFree(Currencies.USDT)!.Value.Amount);
        Assert.Equal(.005m, restored.BalanceTotal(Currencies.BTC)!.Value.Amount);
        Assert.True(restored.Calculated);
        Assert.Equal(opening.EventId, Assert.Single(restored.Events).EventId);
        Assert.Equal(1_000m, Assert.Single(restored.LastEvent.Balances).Total.Amount);

        restored.Apply(opening with
        {
            EventId = Guid.Parse("20100000-0000-0000-0000-000000000002"), EventTime = _ts.AddNanos(1),
            Balances = [AccountBalance.Of(new Money(800m, Currencies.USDT), Money.Zero(Currencies.USDT))],
        });
        restarted.UpdateAccount(restored);
        Assert.Same(eventsBeforeUpdate, store.Lists[eventsKey]);
        Assert.Equal(2, store.ListLength(eventsKey));
        Account latest = Assert.Single(db.LoadAccounts());
        Assert.Equal(2, latest.EventCount);
        Assert.Equal(800m, latest.BalanceTotal(Currencies.USDT)!.Value.Amount);
        Assert.Equal(.005m, latest.BalanceTotal(Currencies.BTC)!.Value.Amount);
    }

    [Fact]
    public void Stale_calculated_balance_snapshot_at_the_same_event_count_cannot_overwrite_newer_balances()
    {
        (RedisCacheDatabase seed, MemoryRedisStore store) = New();
        AccountState opening = new(_account, AccountType.Cash, Currencies.USDT, false,
            [AccountBalance.Of(new Money(1_000m, Currencies.USDT), Money.Zero(Currencies.USDT))],
            [], new Dictionary<string, string>(), Guid.Parse("20100000-0000-0000-0000-000000000011"), _ts, _ts);
        seed.AddAccount(new CashAccount(opening, calculateAccountState: true));

        RedisCacheDatabase readerA = new(_config, store);
        RedisCacheDatabase readerB = new(_config, store);
        Account accountA = Assert.Single(readerA.LoadAccounts());
        Account accountB = Assert.Single(readerB.LoadAccounts());

        accountA.UpdateBalance(AccountBalance.Of(new Money(750m, Currencies.USDT), new Money(50m, Currencies.USDT)));
        readerA.UpdateAccount(accountA);

        accountB.UpdateBalance(AccountBalance.Of(new Money(600m, Currencies.USDT), Money.Zero(Currencies.USDT)));
        Assert.Throws<InvalidOperationException>(() => readerB.UpdateAccount(accountB));

        Account restored = Assert.Single(new RedisCacheDatabase(_config, store).LoadAccounts());
        Assert.Equal(750m, restored.BalanceTotal(Currencies.USDT)!.Value.Amount);
        Assert.Equal(700m, restored.BalanceFree(Currencies.USDT)!.Value.Amount);
    }

    [Fact]
    public void RuntimeModule_state_round_trips_and_a_later_save_replaces_the_fields_of_the_earlier_one()
    {
        (RedisCacheDatabase db, _) = New();
        RuntimeModuleId runtimeModule = new("Watcher-001");

        Assert.Null(db.LoadRuntimeModuleState(runtimeModule));

        db.SaveRuntimeModuleState(runtimeModule, new Dictionary<string, byte[]> { ["seen"] = BitConverter.GetBytes(3), ["note"] = Encoding.UTF8.GetBytes("first") });
        IDictionary<string, byte[]> saved = db.LoadRuntimeModuleState(runtimeModule)!;
        Assert.Equal(3, BitConverter.ToInt32(saved["seen"]));
        Assert.Equal("first", Encoding.UTF8.GetString(saved["note"]));

        db.SaveRuntimeModuleState(runtimeModule, new Dictionary<string, byte[]> { ["seen"] = BitConverter.GetBytes(4) });
        IDictionary<string, byte[]> again = db.LoadRuntimeModuleState(runtimeModule)!;
        Assert.Equal(4, BitConverter.ToInt32(again["seen"]));
        Assert.False(again.ContainsKey("note"), "a field the runtimeModule no longer saves must not come back from the last run");
    }

    [Fact]
    public void A_general_value_is_returned_byte_for_byte_and_an_unknown_key_is_null()
    {
        (RedisCacheDatabase db, _) = New();
        byte[] value = [0x00, 0x7f, 0xff, 0x10];

        db.Add("order-id-counter", value);

        Assert.Equal(value, db.Get("order-id-counter"));
        Assert.Null(db.Get("nothing-was-stored-here"));
    }

    // ----- order lists -----

    [Fact]
    public void An_order_list_is_stored_as_its_orders_ids_and_rebuilt_around_the_orders_that_were_loaded()
    {
        (RedisCacheDatabase db, MemoryRedisStore store) = New();
        Instrument instrument = Instrument();
        Order entry = Submitted(instrument, "O-ENTRY");
        Order exit = Submitted(instrument, "O-EXIT");
        OrderList list = new(new OrderListId("OL-1"), [entry, exit]);

        db.AddOrderList(list);

        Assert.Contains("bytex:TESTER-001:orderlists:OL-1", store.Keys);
        Assert.Equal(["OL-1"], store.SetMembers("bytex:TESTER-001:index:orderlists"));

        // The ids, not the orders: what is stored must not be a second copy of an order that is already stored under
        // its own key, because the copy would stop agreeing with it the first time one of them was filled.
        string stored = Encoding.UTF8.GetString(store.Strings["bytex:TESTER-001:orderlists:OL-1"]);
        Assert.Contains(entry.ClientOrderId.Value, stored, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(OrderInitialized), stored, StringComparison.Ordinal);

        Dictionary<ClientOrderId, Order> loaded = new() { [entry.ClientOrderId] = entry, [exit.ClientOrderId] = exit };
        OrderList back = Assert.Single(db.LoadOrderLists(loaded));

        Assert.Equal(new OrderListId("OL-1"), back.Id);
        Assert.Same(entry, back.Orders[0]);
        Assert.Same(exit, back.Orders[1]);
    }

    [Fact]
    public void The_order_a_lists_orders_were_submitted_in_is_the_order_they_come_back_in()
    {
        // The first order in a list is not just the first: OrderList takes its instrument, its strategy and its time
        // from it, and a bracket's entry leg is what the contingency hangs off.
        (RedisCacheDatabase db, _) = New();
        Instrument instrument = Instrument();
        Order entry = Submitted(instrument, "O-ENTRY");
        Order takeProfit = Submitted(instrument, "O-TP");
        Order stop = Submitted(instrument, "O-STOP");
        db.AddOrderList(new OrderList(new OrderListId("OL-1"), [entry, takeProfit, stop]));

        OrderList back = Assert.Single(db.LoadOrderLists(new Dictionary<ClientOrderId, Order>
        {
            [stop.ClientOrderId] = stop,
            [takeProfit.ClientOrderId] = takeProfit,
            [entry.ClientOrderId] = entry,
        }));

        Assert.Equal([entry.ClientOrderId, takeProfit.ClientOrderId, stop.ClientOrderId], back.Orders.Select(o => o.ClientOrderId));
        Assert.Same(entry, back.First);
    }

    [Fact]
    public void A_list_whose_orders_are_not_all_loaded_is_not_handed_back_as_a_shorter_one()
    {
        // A bracket missing a leg would read as a complete bracket to everything downstream, and the leg it is missing
        // is the one that was going to close the position.
        (RedisCacheDatabase db, _) = New();
        Instrument instrument = Instrument();
        Order entry = Submitted(instrument, "O-ENTRY");
        Order exit = Submitted(instrument, "O-EXIT");
        db.AddOrderList(new OrderList(new OrderListId("OL-1"), [entry, exit]));

        Assert.Empty(db.LoadOrderLists(new Dictionary<ClientOrderId, Order> { [entry.ClientOrderId] = entry }));
    }

    [Fact]
    public void Flushing_removes_every_entity_and_the_indexes_that_found_them()
    {
        (RedisCacheDatabase db, MemoryRedisStore store) = New();
        Instrument instrument = Instrument();
        db.AddCurrency(Currencies.USDT);
        db.AddInstrument(instrument);
        db.AddOrder(FilledOrder(instrument));
        db.SaveRuntimeModuleState(new RuntimeModuleId("Watcher-001"), new Dictionary<string, byte[]> { ["seen"] = [1] });
        db.Add("counter", [2]);
        Order listed = Submitted(instrument);
        db.AddOrderList(new OrderList(new OrderListId("OL-1"), [listed]));

        db.Flush();

        Assert.Empty(store.Keys);
        Assert.Empty(db.LoadOrders());
        Assert.Empty(db.LoadInstruments());
        Assert.Empty(db.LoadCurrencies());
        Assert.Null(db.LoadRuntimeModuleState(new RuntimeModuleId("Watcher-001")));
        Assert.Null(db.Get("counter"));
        Assert.Empty(db.LoadOrderLists(new Dictionary<ClientOrderId, Order>()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Updating_an_account_keeps_every_state_once_including_an_unwritten_prefix(bool add)
    {
        (RedisCacheDatabase db, MemoryRedisStore store) = New();
        AccountState first = new(_account, AccountType.Margin, Currencies.USDT, true,
            [AccountBalance.Of(new Money(200m, Currencies.USDT), Money.Zero(Currencies.USDT))],
            [], new Dictionary<string, string>(), Guid.NewGuid(), _ts, _ts, DefaultLeverage: 4m);
        MarginAccount account = new(first);
        if (add)
        {
            db.AddAccount(account);
        }

        for (int i = 1; i <= 2; i++)
        {
            account.Apply(first with
            {
                Balances = [AccountBalance.Of(new Money(i, Currencies.BTC), Money.Zero(Currencies.BTC))],
                DefaultLeverage = null, EventTime = _ts.AddNanos(i), EventId = Guid.NewGuid(),
            });
        }
        db.UpdateAccount(account);
        db.UpdateAccount(account);
        db.UpdateAccount(account);

        Assert.Equal(3, store.ListLength("bytex:TESTER-001:accounts:SIM-001"));
        MarginAccount restored = Assert.IsType<MarginAccount>(Assert.Single(db.LoadAccounts()));
        Assert.Equal(account.Events.Select(e => e.EventId), restored.Events.Select(e => e.EventId));
        Assert.Equal(4m, restored.DefaultLeverage);
        Assert.Equal(200m, restored.Balance(Currencies.USDT)!.Total.Amount);
        Assert.Equal(2m, restored.Balance(Currencies.BTC)!.Total.Amount);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_duplicated_persisted_fill_cannot_swallow_the_closing_fill(int duplicates)
    {
        (RedisCacheDatabase db, MemoryRedisStore store) = New();
        var instrument = Instrument();
        var instruments = new Dictionary<MarketKey, Instrument> { [instrument.Id] = instrument };
        OrderFilled first = Fill(instrument, Submitted(instrument));
        Position position = new(instrument, first);
        db.AddPosition(position);
        string key = "bytex:TESTER-001:positions:" + position.Id.Value;
        for (int i = 0; i < duplicates; i++)
        {
            store.ListRightPush(key, EventSerializer.Serialize(first));
        }
        Position restored = Assert.Single(db.LoadPositions(instruments));
        Assert.Single(restored.Events);
        restored.Apply(first with { TradeId = new TradeId("T-2"), OrderSide = OrderSide.Sell, EventId = Guid.NewGuid() });
        db.UpdatePosition(restored);
        db.UpdatePosition(restored);
        Position closed = Assert.Single(db.LoadPositions(instruments));
        Assert.True(closed.IsClosed);
        Assert.Equal(restored.Events.Select(e => e.EventId), closed.Events.Select(e => e.EventId));
        Assert.Equal(2, store.ListLength(key));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_duplicate_partial_fill_does_not_replace_a_later_cancellation(int duplicates)
    {
        (RedisCacheDatabase db, MemoryRedisStore store) = New();
        var instrument = Instrument();
        MarketOrder order = Submitted(instrument);
        order.Apply(new OrderAccepted(_moduleHost, _strategy, instrument.Id, order.ClientOrderId, _venueOrderId, _account, Guid.NewGuid(), _ts, _ts));
        OrderFilled partial = Fill(instrument, order) with { LastQty = instrument.MakeQuantity(.1m) };
        order.Apply(partial);
        db.AddOrder(order);
        string key = "bytex:TESTER-001:orders:" + order.ClientOrderId.Value;
        for (int i = 0; i < duplicates; i++)
        {
            store.ListRightPush(key, EventSerializer.Serialize(partial));
        }
        Order restored = Assert.Single(db.LoadOrders());
        Assert.Equal(order.EventCount, restored.EventCount);
        restored.Apply(new OrderCanceled(_moduleHost, _strategy, instrument.Id, order.ClientOrderId, _venueOrderId, _account, Guid.NewGuid(), _ts, _ts));
        db.UpdateOrder(restored);
        db.UpdateOrder(restored);
        Order closed = Assert.Single(db.LoadOrders());
        Assert.Equal(OrderStatus.Canceled, closed.Status);
        Assert.Equal(restored.Events.Select(e => e.EventId), closed.Events.Select(e => e.EventId));
        Assert.Equal(restored.EventCount, store.ListLength(key));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("a:b")]
    [InlineData("a b")]
    [InlineData("a\t")]
    public void Invalid_cache_keys_are_rejected_before_connection_or_storage(string value)
    {
        var config = _config with { ConnectionString = "notAnOption=true" };
        Assert.Throws<ArgumentException>(() => New(config with { KeyPrefix = value }));
        Assert.Throws<ArgumentException>(() => New(config with { ModuleHostId = value }));
    }

    [Fact]
    public void A_stale_order_cannot_replace_the_stored_history()
    {
        (RedisCacheDatabase db, _) = New();
        var instrument = Instrument();
        var order = Submitted(instrument);
        db.AddOrder(order);
        var stale = Assert.Single(db.LoadOrders());
        order.Apply(new OrderAccepted(_moduleHost, _strategy, instrument.Id, order.ClientOrderId, _venueOrderId, _account, Guid.NewGuid(), _ts, _ts));
        db.UpdateOrder(order);
        Assert.Throws<InvalidDataException>(() => db.UpdateOrder(stale));
        Assert.Equal(OrderStatus.Accepted, Assert.Single(db.LoadOrders()).Status);
    }
}
