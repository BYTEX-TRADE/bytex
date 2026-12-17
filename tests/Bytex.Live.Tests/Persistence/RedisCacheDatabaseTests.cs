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
public sealed class RedisCacheDatabaseTests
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

        order = Assert.IsType<MarketOrder>(Assert.Single(db.LoadOrders()));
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

    [Fact]
    public void UpdatePosition_preserves_a_closing_fill_when_a_stale_writer_updates()
    {
        (RedisCacheDatabase db, MemoryRedisStore store) = New();
        Instrument instrument = Instrument();
        OrderFilled open = Fill(instrument, Submitted(instrument));
        Position stale = new(instrument, open);
        Position current = new(instrument, open);
        current.Apply(open with { TradeId = new TradeId("T-2"), EventId = Guid.NewGuid(), OrderSide = OrderSide.Sell });
        db.AddPosition(current);
        store.Deleted.Clear();

        Assert.Throws<InvalidOperationException>(() => db.UpdatePosition(stale));

        Assert.Empty(store.Deleted);
        Position afterRestart = Assert.Single(db.LoadPositions(new Dictionary<MarketKey, Instrument> { [instrument.Id] = instrument }));
        Assert.True(afterRestart.IsClosed);
        Assert.Equal(2, afterRestart.EventCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UpdateOrder_rejects_a_divergent_prefix_with_or_without_new_events(bool append)
    {
        (RedisCacheDatabase db, MemoryRedisStore store) = New();
        Instrument instrument = Instrument();
        MarketOrder order = Submitted(instrument, "O-1");
        db.AddOrder(order);
        string key = "bytex:TESTER-001:orders:O-1";
        store.Lists[key][0] = EventSerializer.Serialize(order.InitEvent with { EventId = Guid.NewGuid() });
        string[] before = [.. store.ListRange(key)];
        store.Deleted.Clear();
        if (append)
        {
            order.Apply(new OrderAccepted(_moduleHost, _strategy, instrument.Id, order.ClientOrderId, _venueOrderId, _account, Guid.NewGuid(), _ts, _ts));
        }

        Assert.Throws<InvalidOperationException>(() => db.UpdateOrder(order));
        Assert.Empty(store.Deleted);
        Assert.Equal(before, store.ListRange(key));
    }

    [Fact]
    public void UpdatePosition_rejects_a_reloaded_stream_with_a_duplicate_fill()
    {
        (RedisCacheDatabase db, MemoryRedisStore store) = New();
        Instrument instrument = Instrument();
        MarketOrder openingOrder = Submitted(instrument, "O-OPEN");
        OrderFilled openFill = Fill(instrument, openingOrder);
        Position position = new(instrument, openFill);
        db.AddPosition(position);

        string key = "bytex:TESTER-001:positions:P-1";
        store.ListRightPush(key, store.ListRange(key)[0]);

        Dictionary<MarketKey, Instrument> instruments = new() { [instrument.Id] = instrument };
        Position reloaded = Assert.Single(db.LoadPositions(instruments));
        Assert.Equal(1, reloaded.EventCount);

        MarketOrder closingOrder = Submitted(instrument, "O-CLOSE");
        OrderFilled closeFill = new(
            _moduleHost, _strategy, instrument.Id, closingOrder.ClientOrderId, new VenueOrderId("V-2"), _account,
            new TradeId("T-2"), new PositionId("P-1"), OrderSide.Sell, OrderType.Market,
            instrument.MakeQuantity(0.5m), instrument.MakePrice(51_000m), Currencies.USDT,
            new Money(25m, Currencies.USDT), LiquiditySide.Taker, Guid.NewGuid(), _ts.AddNanos(1), _ts.AddNanos(1));
        reloaded.Apply(closeFill);
        string[] before = [.. store.ListRange(key)];
        Assert.Throws<InvalidOperationException>(() => db.UpdatePosition(reloaded));
        Assert.Equal(before, store.ListRange(key));
    }

    [Fact]
    public void UpdateOrder_rejects_a_reloaded_stream_with_a_duplicate_fill()
    {
        (RedisCacheDatabase db, MemoryRedisStore store) = New();
        Instrument instrument = Instrument();
        MarketOrder order = Submitted(instrument, "O-PARTIAL");
        order.Apply(new OrderAccepted(_moduleHost, _strategy, instrument.Id, order.ClientOrderId, _venueOrderId, _account, Guid.NewGuid(), _ts, _ts));
        OrderFilled partial = new(
            _moduleHost, _strategy, instrument.Id, order.ClientOrderId, _venueOrderId, _account,
            new TradeId("T-PART-1"), new PositionId("P-1"), OrderSide.Buy, OrderType.Market,
            instrument.MakeQuantity(0.2m), instrument.MakePrice(50_000m), Currencies.USDT,
            new Money(10m, Currencies.USDT), LiquiditySide.Taker, Guid.NewGuid(), _ts, _ts);
        order.Apply(partial);
        db.AddOrder(order);

        string key = "bytex:TESTER-001:orders:" + order.ClientOrderId.Value;
        store.ListRightPush(key, store.ListRange(key)[^1]);

        Order reloaded = Assert.Single(db.LoadOrders());
        Assert.Equal(4, reloaded.EventCount);

        reloaded.Apply(new OrderCanceled(_moduleHost, _strategy, instrument.Id, reloaded.ClientOrderId, _venueOrderId, _account, Guid.NewGuid(), _ts.AddNanos(1), _ts.AddNanos(1)));
        string[] before = [.. store.ListRange(key)];
        Assert.Throws<InvalidOperationException>(() => db.UpdateOrder(reloaded));
        Assert.Equal(before, store.ListRange(key));
    }
}
