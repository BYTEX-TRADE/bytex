using System.Reflection;
using System.Text.Json;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Serialization;
using Bytex.Core.Model.Commands;
using Bytex.Live.Sandbox;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests.Sandbox;

public sealed partial class SandboxExecutionClientTests
{
    public sealed class BatchTwoSandboxTests
    {
        [Fact]
        public async Task Issue5992_NamedJsonLegUsesTheSameIdentityForVenueAndReconciliation()
        {
            var id = new PositionId("hedge-7");
            var json = JsonSerializer.Serialize(new
            {
                marketKey = TestInstruments.BtcUsdt().Id.Value, side = PositionSide.Long,
                quantity = 1m, avgPx = 100m, positionId = id,
            }, BytexJson.Options);
            var position = JsonSerializer.Deserialize<SandboxRestoredPosition>(json, BytexJson.Options)!;
            using Harness h = new(new SandboxExecutionClientConfig
            {
                Venue = "BINANCE", OmsType = OmsType.Hedging, AccountType = AccountType.Margin,
                StartingBalances = ["10000 USDT"], Restore = new SandboxRestoreConfig { Positions = [position] },
            });
            await h.ConnectAsync();
            var mass = (await h.Client.GenerateMassStatusAsync(null, CancellationToken.None))!;
            Assert.Equal(id, Assert.Single(mass.FillReports).VenuePositionId);
            Assert.Equal(id, Assert.Single(mass.PositionReports).VenuePositionId);
        }

        [Fact]
        public async Task NamedHedgeLegsOnOneMarketRestoreWithDistinctOpeningFills()
        {
            var market = TestInstruments.BtcUsdt().Id;
            var buy = new SandboxRestoredPosition
            {
                MarketKey = market.Value, Side = PositionSide.Long, Quantity = 1m, AvgPx = 100m,
                PositionId = new PositionId("long-leg"),
            };
            var sell = buy with { PositionId = new PositionId("short-leg"), Side = PositionSide.Short, AvgPx = 105m };
            SandboxExecutionClientConfig Config(SandboxRestoredPosition other) => new()
            {
                Venue = "BINANCE", OmsType = OmsType.Hedging, AccountType = AccountType.Margin,
                StartingBalances = ["10000 USDT"], Restore = new SandboxRestoreConfig { Positions = [buy, other] },
            };

            using var h = new Harness(Config(sell));
            await h.ConnectAsync();
            var status = (await h.Client.GenerateMassStatusAsync(null, CancellationToken.None))!;
            Assert.Equal(0m, h.Client.Exchange.NetPosition(market));
            Assert.Equal(2, status.PositionReports.Count);
            Assert.Contains(status.PositionReports, p => p.VenuePositionId == buy.PositionId && p.PositionSide == PositionSide.Long);
            Assert.Contains(status.PositionReports, p => p.VenuePositionId == sell.PositionId && p.PositionSide == PositionSide.Short);
            Assert.Equal(2, status.FillReports.Select(f => f.TradeId).Distinct().Count());
            Assert.Equal(2, status.OrderReports.Select(o => o.VenueOrderId).Distinct().Count());
            Assert.Equal(2, status.OrderReports.Select(o => o.ClientOrderId).Distinct().Count());

            using var ambiguous = new Harness(Config(sell with { PositionId = null }));
            await Assert.ThrowsAsync<InvalidOperationException>(ambiguous.ConnectAsync);
            Assert.Equal(0m, ambiguous.Client.Exchange.NetPosition(market));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task A_hedge_opening_cannot_be_a_resting_order_or_its_sibling(bool sibling)
        {
            var market = TestInstruments.BtcUsdt().Id;
            var leg = new SandboxRestoredPosition
            {
                MarketKey = market.Value, Side = PositionSide.Long, Quantity = 1m, AvgPx = 100m,
                PositionId = new PositionId("long-leg"),
            };
            var order = sibling ? Limit with { LinkedOrderIds = ["HEDGE-long-leg"] }
                : Limit with { ClientOrderId = "HEDGE-long-leg" };
            using var h = new Harness(new SandboxExecutionClientConfig
            {
                Venue = "BINANCE", OmsType = OmsType.Hedging, AccountType = AccountType.Margin,
                StartingBalances = ["10000 USDT"], Restore = new SandboxRestoreConfig { Positions = [leg], Orders = [order] },
            });

            var error = await Assert.ThrowsAsync<InvalidOperationException>(h.ConnectAsync);
            Assert.Contains(sibling ? "sibling" : "HEDGE-long-leg", error.Message, StringComparison.Ordinal);
            Assert.False(h.Client.IsConnected);
            Assert.Equal(0m, h.Client.Exchange.NetPosition(market));
            Assert.Empty(h.TradingRuntime.Cache.PositionsOpen());
        }

        private static SandboxRestoredOrder Limit => new()
        {
            MarketKey = TestInstruments.BtcUsdt().Id.Value, ClientOrderId = "restored",
            Side = OrderSide.Buy, Type = OrderType.Limit, Quantity = 1m, Price = 100m,
        };

        private static Harness WithOrder(SandboxRestoredOrder order) => new(new SandboxExecutionClientConfig
        {
            Venue = "BINANCE", StartingBalances = ["10000 USDT"], Restore = new SandboxRestoreConfig { Orders = [order] },
        });

        private static async Task<OrderStatusReport> Report(Harness h)
        {
            var status = await h.Client.GenerateMassStatusAsync(null, CancellationToken.None);
            return Assert.Single(status!.OrderReports);
        }

        [Theory]
        [InlineData(OrderType.Limit)]
        [InlineData(OrderType.StopMarket)]
        public async Task Issue4069_BothKindsOfRestingPriceMustSurviveTickRounding(OrderType type)
        {
            SandboxRestoredOrder At(decimal level) => type == OrderType.Limit ? Limit with { Price = level }
                : Limit with { Type = type, Price = null, TriggerPrice = level };
            using var invalid = WithOrder(At(0.00001m));
            await Assert.ThrowsAsync<InvalidOperationException>(invalid.ConnectAsync);
            Assert.False(invalid.Client.IsConnected);
            using var valid = WithOrder(At(0.01m));
            await valid.ConnectAsync();
            var restored = await Report(valid);
            Assert.Equal(0.01m, (restored.Price ?? restored.TriggerPrice)!.Value.Value);
        }

        [Fact]
        public async Task Issue4295_InversePositionUsesSettlementMoneyForCommission()
        {
            var inverse = new CryptoPerpetual(new InstrumentSpec
            {
                Id = new MarketKey(new Symbol("BTCUSD-PERP"), new Venue("BINANCE")), RawSymbol = new Symbol("BTCUSD"),
                AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap, IsInverse = true,
                BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.BTC, QuoteCurrency = Currencies.USD,
                PricePrecision = 2, PriceIncrement = new Price(0.01m, 2), SizePrecision = 0, SizeIncrement = new Quantity(1m, 0),
            });
            using Harness h = new(new SandboxExecutionClientConfig
            {
                Venue = "BINANCE", StartingBalances = ["100 BTC"], AccountType = AccountType.Margin,
                Restore = new SandboxRestoreConfig
                {
                    Positions = [new() { MarketKey = inverse.Id.Value, Side = PositionSide.Long, AvgPx = 30000m, Quantity = 1m }],
                },
            });
            h.TradingRuntime.Cache.AddInstrument(inverse);
            await h.ConnectAsync();
            var status = await h.Client.GenerateMassStatusAsync(null, CancellationToken.None);
            Assert.Equal(Money.Zero(Currencies.BTC), Assert.Single(status!.FillReports).Commission);
        }

        [Theory]
        [InlineData(TimeInForce.Ioc, OrderType.Limit)]
        [InlineData(TimeInForce.Fok, OrderType.StopLimit)]
        public async Task Issue4661_ImmediateInstructionsCannotBeRecoveredAsWorking(TimeInForce tif, OrderType type)
        {
            using var invalid = WithOrder(Limit with { Type = type, TimeInForce = tif, TriggerPrice = 99m });
            await Assert.ThrowsAsync<InvalidOperationException>(invalid.ConnectAsync);
            using var valid = WithOrder(Limit);
            await valid.ConnectAsync();
            Assert.Equal(TimeInForce.Gtc, (await Report(valid)).TimeInForce);
        }

        private static SandboxRestoredOrder GoodUntil(UnixNanos? expiration)
        {
            var json = JsonSerializer.Serialize(new
            {
                Limit.ClientOrderId, Limit.MarketKey, Limit.Side, Limit.Type, Limit.Price, Limit.Quantity,
                timeInForce = TimeInForce.Gtd, expireTime = expiration,
            }, BytexJson.Options);
            return JsonSerializer.Deserialize<SandboxRestoredOrder>(json, BytexJson.Options)!;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Issue4914_AValidFutureExpirationIsMandatoryAndSurvivesReconciliation(bool future)
        {
            var time = _t0.AddNanos(90_000_000_007L);
            using var h = WithOrder(GoodUntil(future ? time : null));
            if (!future)
            {
                await Assert.ThrowsAsync<InvalidOperationException>(h.ConnectAsync);
                using var expired = WithOrder(GoodUntil(_t0));
                await Assert.ThrowsAsync<InvalidOperationException>(expired.ConnectAsync);
                return;
            }

            await h.ConnectAsync();
            var order = await Report(h);
            Assert.Equal(TimeInForce.Gtd, order.TimeInForce);
            Assert.Equal(time, order.ExpireTime);
        }

        private static void Publish(Harness h, int second)
        {
            var instrument = h.Instrument;
            var at = _t0.Add(TimeSpan.FromSeconds(second));
            if (at > h.Clock.Timestamp) { h.Clock.SetTime(at); }
            CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
            h.TradingRuntime.Services.MessageBus.Publish(Topics.Bars(series), new Bar(series,
                instrument.MakePrice(100), instrument.MakePrice(105), instrument.MakePrice(88), instrument.MakePrice(100),
                instrument.MakeQuantity(10), at, at));
        }

        private static LimitOrder BuyLow(Harness h)
        {
            var order = h.Strategy.Orders.Limit(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(1), h.Instrument.MakePrice(90));
            h.Strategy.Submit(order);
            Assert.Equal(OrderStatus.Accepted, order.Status);
            return order;
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Issue5826_TheCandleCannotReplayEarlierTicksAgainstANewOrder(bool trade)
        {
            using Harness h = new();
            await h.ConnectAsync();
            if (trade)
            {
                var t = _t0.Add(TimeSpan.FromSeconds(35));
                h.Clock.SetTime(t);
                h.TradingRuntime.MarketDataService.OnData(new TradeTick(h.Instrument.Id, h.Instrument.MakePrice(100),
                    h.Instrument.MakeQuantity(2), AggressorSide.Buyer, new TradeId("earlier-trade"), t, t));
            }
            else
            {
                h.Quote(99, 100, 35);
            }
            h.Clock.SetTime(_t0.Add(TimeSpan.FromSeconds(55)));
            var order = BuyLow(h);
            Publish(h, 60);
            Assert.Equal(0m, order.FilledQuantity.Value);
            h.Quote(89, 90, 61);
            Assert.Equal(OrderStatus.Filled, order.Status);
        }

        [Fact]
        public async Task Issue5961_RepublishingAnUnchangedBookDoesNotRenewItsDepth()
        {
            using Harness h = new();
            await h.ConnectAsync();
            decimal Buy()
            {
                var order = h.Strategy.Orders.Market(h.Instrument.Id, OrderSide.Buy, h.Instrument.MakeQuantity(1));
                h.Strategy.Submit(order);
                return order.FilledQuantity.Value;
            }
            h.Book(99, 1, 100, 1, 1);
            Assert.Equal(1m, Buy());
            h.TradingRuntime.Services.MessageBus.Publish(Topics.BookSnapshots(h.Instrument.Id), h.TradingRuntime.Cache.OrderBook(h.Instrument.Id)!);
            Assert.Equal(0m, Buy());
            h.Book(99, 1, 101, 2, 2);
            Assert.Equal(1m, Buy());
        }

        [Fact]
        public async Task Issue5986_ARepeatedOrOlderFinalCloseCannotMatchANewerOrder()
        {
            using Harness h = new();
            await h.ConnectAsync();
            Publish(h, 120);
            var order = BuyLow(h);
            Publish(h, 120);
            Publish(h, 60);
            Assert.Equal(0m, order.FilledQuantity.Value);
            Publish(h, 180);
            Assert.Equal(OrderStatus.Filled, order.Status);
        }

        [Fact]
        public async Task Issue5998_MatchingResumesOnlyOnAWhollyFreshProviderInterval()
        {
            using Harness h = new();
            await h.ConnectAsync();
            h.Clock.SetTime(_t0.Add(TimeSpan.FromSeconds(30)));
            h.Client.RequireFreshMarket();
            var order = BuyLow(h);
            Publish(h, 60);
            Assert.Equal(0m, order.FilledQuantity.Value);
            Publish(h, 120);
            Assert.Equal(OrderStatus.Filled, order.Status);
        }

        private sealed class Checkpoint : IDisposable
        {
            private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("bytex-venue-");
            internal void Attach(Harness h) => h.Client.AttachDurableStore(_root.FullName, true, () => { }, () => true);
            public void Dispose() => _root.Delete(recursive: true);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Issue5405_PreflightFailureDoesNotPoisonTheCheckpointOwner(bool wrongVersion)
        {
            using Checkpoint root = new();
            using Harness h = new();
            root.Attach(h);
            await h.ConnectAsync();
            h.Client.OnHostReconciled();
            var store = (SandboxDurableStore)typeof(SandboxExecutionClient).GetField("_durable", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(h.Client)!;
            var valid = store.Read()!;
            var bad = wrongVersion ? valid with { Version = 2 } : valid with { Scope = "foreign" };
            Assert.Throws<InvalidDataException>(() => store.Save(bad));
            Assert.Null(Record.Exception(() => store.Save(valid)));
            Assert.Equal(valid.ContentSha256, store.Read()!.ContentSha256);
        }

        [Fact]
        public async Task Issue5976_ResubscribeTheRetainedVenueWithoutColdRestoringItsCache()
        {
            using Checkpoint root = new();
            using Harness h = new();
            root.Attach(h);
            await h.ConnectAsync();
            h.Client.OnHostReconciled();
            h.Quote(99, 100, 1);
            var order = BuyLow(h);
            await h.Client.DisconnectAsync(CancellationToken.None);
            Assert.Null(await Record.ExceptionAsync(h.ConnectAsync));
            h.Quote(89, 90, 2);
            Assert.Equal(OrderStatus.Filled, order.Status);
            Assert.Single(h.Strategy.OrderEvents.OfType<OrderFilled>());
        }

        [Fact]
        public async Task Issue4339_AnAbsentNativeNetRowCanRepresentTwoOffsettingHostLegs()
        {
            using Checkpoint root = new();
            using (Harness first = new())
            {
                root.Attach(first);
                await first.ConnectAsync();
                var market = first.Instrument;
                foreach (var side in new[] { OrderSide.Buy, OrderSide.Sell })
                {
                    var fill = new OrderFilled(first.TradingRuntime.Services.ModuleHostId, new StrategyId("Leg-001"), market.Id,
                        new ClientOrderId($"order-{side}"), new VenueOrderId($"venue-{side}"), first.Client.AccountId,
                        new TradeId($"trade-{side}"), new PositionId($"id-{side}"), side, OrderType.Market,
                        market.MakeQuantity(1), market.MakePrice(100), market.QuoteCurrency, Money.Zero(market.SettlementCurrency),
                        LiquiditySide.Taker, Guid.NewGuid(), _t0, _t0);
                    first.TradingRuntime.Cache.AddPosition(new Position(market, fill));
                }
                first.Client.OnHostReconciled();
            }
            using Harness second = new();
            root.Attach(second);
            Assert.Null(await Record.ExceptionAsync(second.ConnectAsync));
            var legs = second.TradingRuntime.Cache.PositionsOpen();
            Assert.Equal(2, legs.Count);
            Assert.Contains(legs, p => p.Id == new PositionId("id-Buy") && p.SignedQuantity == 1m);
            Assert.Contains(legs, p => p.Id == new PositionId("id-Sell") && p.SignedQuantity == -1m);
        }
    }
}
