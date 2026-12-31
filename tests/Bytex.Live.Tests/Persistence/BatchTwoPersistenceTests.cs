using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Tests.Support;
using Bytex.Persistence.Redis;

namespace Bytex.Live.Tests.Persistence;

public sealed partial class RedisCacheDatabaseTests
{
    public sealed class BatchTwoPersistenceTests
    {
        private const string Prefix = "bytex:TESTER-001:";

        [Theory]
        [InlineData("currencies")]
        [InlineData("instruments")]
        [InlineData("orderlists")]
        public async Task Issue3516_CorruptRowsAreIdentifiedWithoutDiscardingTheCollection(string kind)
        {
            using CapturingLoggerFactory logs = new();
            MemoryRedisStore store = new();
            using RedisCacheDatabase database = new(_config, store, logs);
            string corrupt = kind switch { "currencies" => "BAD", "instruments" => "bx-market:v2/BAD/BTCUSDT", _ => "B" };
            store.SetAdd(Prefix + "index:" + kind, corrupt);
            store.StringSet(Prefix + kind + ":" + corrupt, "{"u8.ToArray());
            if (kind == "currencies")
            {
                database.AddCurrency(new Currency("AAA", 8, 0, "One", CurrencyType.Crypto));
                database.AddCurrency(new Currency("CCC", 8, 0, "Two", CurrencyType.Crypto));
                Assert.Equal(new[] { "AAA", "CCC" }, database.LoadCurrencies().Select(c => c.Code));
            }
            else if (kind == "instruments")
            {
                database.AddInstrument(TestInstruments.BtcUsdt("AAA"));
                database.AddInstrument(TestInstruments.BtcUsdt("CCC"));
                Assert.Equal(new[] { "AAA", "CCC" }, database.LoadInstruments().Select(m => m.Id.Venue.Value));
            }
            else
            {
                Dictionary<ClientOrderId, Order> orders = [];
                foreach (string key in new[] { "A", "C" })
                {
                    var order = Submitted(Instrument(), "order-" + key);
                    orders.Add(order.ClientOrderId, order);
                    database.AddOrderList(new OrderList(new OrderListId(key), [order]));
                }
                Assert.Equal(new[] { "A", "C" }, database.LoadOrderLists(orders).Select(l => l.Id.Value));
            }
            Assert.Contains(kind, await logs.WaitForAsync(corrupt));
        }

        [Fact]
        public void Issue3850_MatchingTailCannotAuthorizeAppendingToAnUnrelatedStream()
        {
            var (db, store) = New();
            using (db)
            {
                var order = Submitted(Instrument());
                db.AddOrder(order);
                string key = Prefix + "orders:" + order.ClientOrderId.Value;
                var first = (OrderInitialized)order.Events[0];
                store.Lists[key][0] = EventSerializer.Serialize(first with { EventId = Guid.NewGuid() });
                var before = store.ListRange(key).ToArray();
                order.Apply(new OrderAccepted(_moduleHost, _strategy, order.MarketKey, order.ClientOrderId, _venueOrderId, _account, Guid.NewGuid(), _ts, _ts));
                Assert.Throws<InvalidDataException>(() => db.UpdateOrder(order));
                Assert.Equal(before, store.ListRange(key));
            }
        }

        [Theory]
        [InlineData("clientOrderId")]
        [InlineData("marketKey")]
        [InlineData("tags")]
        [InlineData("linkedOrderIds")]
        [InlineData("balances")]
        [InlineData("accountId")]
        [InlineData("margins")]
        public void Issue4721_RequiredEventIdentityAndCollectionsCannotBeOmitted(string member)
        {
            bool account = member is "balances" or "margins" or "accountId";
            string json;
            if (account)
            {
                var state = new AccountState(_account, AccountType.Cash, Currencies.USDT, true, [], [], new Dictionary<string, string>(), Guid.NewGuid(), _ts, _ts);
                json = EventSerializer.Serialize(state);
                var decoded = EventSerializer.DeserializeAccountState(json)!;
                Assert.Equal(_account, decoded.AccountId);
                Assert.Empty(decoded.Balances);
                Assert.Empty(decoded.Margins);
            }
            else
            {
                var order = Submitted(Instrument());
                json = EventSerializer.Serialize(order.Events[0]);
                var decoded = Assert.IsType<OrderInitialized>(EventSerializer.DeserializeOrderEvent(json));
                Assert.Equal(order.ClientOrderId, decoded.ClientOrderId);
                Assert.NotNull(decoded.Tags);
                Assert.NotNull(decoded.LinkedOrderIds);
            }
            var envelope = JsonNode.Parse(json)!;
            Assert.True(envelope["payload"]!.AsObject().Remove(member));
            var truncated = envelope.ToJsonString();
            if (account) { Assert.Throws<JsonException>(() => EventSerializer.DeserializeAccountState(truncated)); }
            else { Assert.Throws<JsonException>(() => EventSerializer.DeserializeOrderEvent(truncated)); }
        }

        [Fact]
        public async Task Issue4892_NonInitialHistoryIdentifiesTheSkippedKey()
        {
            using CapturingLoggerFactory logs = new();
            MemoryRedisStore store = new();
            using RedisCacheDatabase db = new(_config, store, logs);
            foreach (string key in new[] { "A", "B", "C" }) { db.AddOrder(Submitted(Instrument(), key)); }
            store.Lists[Prefix + "orders:B"].RemoveAt(0);
            Assert.Equal(new[] { "A", "C" }, db.LoadOrders().Select(o => o.ClientOrderId.Value));
            var error = await Record.ExceptionAsync(async () =>
            {
                string diagnostic = await logs.WaitForAsync("orders entry B", TimeSpan.FromSeconds(2));
                Assert.Contains("OrderInitialized", diagnostic);
            });
            Assert.Null(error);
        }
    }
}
