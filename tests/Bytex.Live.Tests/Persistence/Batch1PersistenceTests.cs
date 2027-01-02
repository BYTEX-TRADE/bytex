using System.Globalization;
using Bytex.Core.Caching;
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
using Bytex.Live.Persistence;
using Bytex.Live.Tests.Support;
using Bytex.Persistence.Postgres;
using Bytex.Persistence.Redis;

namespace Bytex.Live.Tests.Persistence;

public sealed class Batch1PersistenceTests
{
    [Theory]
    [InlineData(true, "unit:west")]
    [InlineData(false, "unit:west")]
    [InlineData(true, "unit west")]
    [InlineData(false, "unit\twest")]
    public void Issue3512_A_namespace_component_is_validated_before_allocating_a_connection(bool prefix, string component)
    {
        var config = new PostgresCacheConfig
        {
            CreateSchema = false, ModuleHostId = prefix ? "worker" : component, KeyPrefix = prefix ? component : "work",
        };
        Assert.Throws<ArgumentException>(() =>
            new PostgresCacheDatabase(config, null, _ => throw new InvalidOperationException("Unexpected allocation.")));
    }

    [Fact]
    public async Task Issue4590_Journal_recovers_the_first_event_following_a_torn_record()
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory("journal-tail-");
        try
        {
            await using var store = new NodeStore(new NodeStoreConfig { Directory = temp.FullName, JournalDays = 0 });
            var timestamp = UnixNanos.FromSeconds(15);
            string day = timestamp.ToDateTimeUtc().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            await File.WriteAllTextAsync(Path.Combine(store.JournalDirectory, day + ".jsonl"), "{\"kind\":");
            store.Append(new JournalRecord(timestamp, "orderEvent", Source: "OrderCanceled", Message: "survivor"));
            await store.FlushAsync();
            var record = Assert.Single(store.Read());
            Assert.Equal("survivor", record.Message);
        }
        finally
        {
            temp.Delete(true);
        }
    }

    // A read at the end of each store mutation models a second client between operations.
    private sealed class ObservedStore : IRedisStore
    {
        internal readonly MemoryRedisStore Inner = new();
        internal Action? AfterMutation { get; set; }
        private void Write(Action write)
        {
            write();
            AfterMutation?.Invoke();
        }

        public byte[]? StringGet(string key) => Inner.StringGet(key);
        public void StringSet(string key, byte[] value) => Write(() => Inner.StringSet(key, value));
        public bool TryReplaceString(string key, byte[]? expected, byte[] value)
        {
            bool replaced = Inner.TryReplaceString(key, expected, value);
            if (replaced) { AfterMutation?.Invoke(); }
            return replaced;
        }
        public IReadOnlyList<string> SetMembers(string key) => Inner.SetMembers(key);
        public void SetAdd(string key, string member) => Write(() => Inner.SetAdd(key, member));
        public void SetRemove(string key, string member) => Write(() => Inner.SetRemove(key, member));
        public IReadOnlyList<string> ListRange(string key) => Inner.ListRange(key);
        public long ListLength(string key) => Inner.ListLength(key);
        public string? ListLast(string key) => Inner.ListLast(key);
        public void ReplaceList(string key, int expectedCount, IReadOnlyList<string> values) =>
            Write(() => Inner.ReplaceList(key, expectedCount, values));
        public void ListRightPush(string key, string value) => Write(() => Inner.ListRightPush(key, value));
        public void KeyDelete(string key) => Write(() => Inner.KeyDelete(key));
        public IReadOnlyDictionary<string, byte[]> HashGetAll(string key) => Inner.HashGetAll(key);
        public void HashSet(string key, IReadOnlyDictionary<string, byte[]> fields) => Write(() => Inner.HashSet(key, fields));
        public void StreamAdd(string key, IReadOnlyDictionary<string, byte[]> fields, int maxLength) =>
            Write(() => Inner.StreamAdd(key, fields, maxLength));
    }

    [Theory]
    [InlineData("orders")]
    [InlineData("positions")]
    [InlineData("accounts")]
    public void Issue5351_Replacing_an_event_history_exposes_only_complete_snapshots(string kind)
    {
        var store = new ObservedStore();
        using var db = new RedisCacheDatabase(new RedisCacheConfig { ModuleHostId = "review" }, store);
        MarketKey market = MarketKey.Parse("bx-market:v2/SIM/BTCUSD");
        var instrument = new CurrencyPair(new InstrumentSpec
        {
            Id = market, AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
            BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USD, PricePrecision = 2,
            SizePrecision = 0, PriceIncrement = new Price(.01m, 2), SizeIncrement = new Quantity(1m, 0),
        });
        var prices = new Dictionary<MarketKey, Instrument> { [market] = instrument };
        var orders = new OrderFactory(new ModuleHostId("Review"), new StrategyId("R-001"), new TestClock());
        var order = orders.Market(market, OrderSide.Buy, instrument.MakeQuantity(3m));
        AccountId accountId = new("SIM-001");
        var state = new AccountState(accountId, AccountType.Cash, Currencies.USD, true,
            [AccountBalance.Of(new Money(500m, Currencies.USD), Money.Zero(Currencies.USD))], [],
            new Dictionary<string, string>(), Guid.NewGuid(), default, default);
        CashAccount account = new(state);
        var fill = new OrderFilled(order.ModuleHostId, order.StrategyId, market, order.ClientOrderId, new VenueOrderId("leg"),
            accountId, new TradeId("first"), new PositionId("leg"), OrderSide.Buy, OrderType.Market,
            instrument.MakeQuantity(1), instrument.MakePrice(10), Currencies.USD, Money.Zero(Currencies.USD),
            LiquiditySide.Taker, Guid.NewGuid(), default, default);
        Position position = new(instrument, fill);

        Action save = kind switch
        {
            "orders" => () => db.AddOrder(order),
            "accounts" => () => db.AddAccount(account),
            _ => () => db.AddPosition(position),
        };
        int Count() => kind switch
        {
            "orders" => db.LoadOrders().SingleOrDefault()?.Events.Count ?? 0,
            "accounts" => db.LoadAccounts().SingleOrDefault()?.Events.Count ?? 0,
            _ => db.LoadPositions(prices).SingleOrDefault()?.Events.Count ?? 0,
        };

        save();
        order.Apply(new OrderAccepted(order.ModuleHostId, order.StrategyId, market, order.ClientOrderId, fill.VenueOrderId,
            accountId, Guid.NewGuid(), default, default));
        order.Apply(fill);
        account.Apply(state with { EventId = Guid.NewGuid() });
        account.Apply(state with { EventId = Guid.NewGuid() });
        position.Apply(fill with { TradeId = new TradeId("second"), EventId = Guid.NewGuid() });
        position.Apply(fill with { TradeId = new TradeId("third"), EventId = Guid.NewGuid() });

        var observed = new List<int>();
        store.AfterMutation = () => observed.Add(Count());
        save();
        Assert.NotEmpty(observed);
        Assert.All(observed, count => Assert.Contains(count, new[] { 1, 3 }));
        Assert.Equal(3, Count());

        store.AfterMutation = () => throw new IOException("lost response after commit");
        Assert.Throws<IOException>(save);
        Assert.Equal(3, Count());
    }

    [Fact]
    public void Issue5994_Checkpoint_replacement_is_visible_as_one_complete_snapshot()
    {
        var store = new ObservedStore();
        using var db = new RedisCacheDatabase(new RedisCacheConfig { ModuleHostId = "review" }, store);
        var id = new RuntimeModuleId("counter");
        db.SaveRuntimeModuleState(id, new Dictionary<string, byte[]> { ["old"] = [1] });
        var next = new Dictionary<string, byte[]> { ["phase"] = [2], ["sum"] = [3] };
        string Snapshot() => string.Join(",", db.LoadRuntimeModuleState(id)?.Keys.Order(StringComparer.Ordinal) ?? Enumerable.Empty<string>());
        List<string> observed = [];
        store.AfterMutation = () => observed.Add(Snapshot());
        db.SaveRuntimeModuleState(id, next);
        Assert.NotEmpty(observed);
        Assert.All(observed, value => Assert.Contains(value, new[] { "old", "phase,sum" }));
        Assert.Equal("phase,sum", Snapshot());
        store.AfterMutation = () => throw new IOException("lost response after commit");
        Assert.Throws<IOException>(() => db.SaveRuntimeModuleState(id, next));
        Assert.Equal("phase,sum", Snapshot());
    }
}
