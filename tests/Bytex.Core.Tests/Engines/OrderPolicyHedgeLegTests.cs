using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// On a hedging venue an order that names a position acts on that leg alone. Judging it by the account's net position
// refused to close one side of a hedged pair, and let an addition to a leg past the margin check.
public class OrderPolicyHedgeLegTests
{
    [Theory]
    [InlineData("1.000")]
    [InlineData("0.400")]
    public void Closing_one_leg_of_a_hedged_pair_posts_no_margin(string quantity)
    {
        using Hedged h = new(longLeg: "1.000", shortLeg: "1.000");
        h.Balance(total: 5_100m, locked: 5_000m);

        Order close = h.Submit(OrderSide.Sell, quantity, h.Long);

        Assert.Empty(close.Events.OfType<OrderDenied>());
        Assert.Contains(h.Harness.Client.Commands.OfType<SubmitOrder>(), c => c.Order.ClientOrderId == close.ClientOrderId);
    }

    [Theory]
    [InlineData(1_000, false)]
    [InlineData(3_000, true)]
    public void Crossing_the_named_leg_posts_margin_for_the_excess_only(int free, bool approved)
    {
        using Hedged h = new(longLeg: "1.000", shortLeg: "1.000");
        h.Balance(total: free, locked: 0m);

        Order order = h.Submit(OrderSide.Sell, "2.000", h.Long);

        Assert.Equal(approved, !order.Events.OfType<OrderDenied>().Any());
        Assert.All(order.Events.OfType<OrderDenied>(), d => Assert.StartsWith("INSUFFICIENT_MARGIN: 2500", d.Reason, StringComparison.Ordinal));
    }

    [Fact]
    public void Adding_to_a_leg_posts_margin_although_the_net_position_points_the_other_way()
    {
        using Hedged h = new(longLeg: "1.000", shortLeg: "3.000");
        h.Balance(total: 10_100m, locked: 10_000m);

        Order add = h.Submit(OrderSide.Buy, "1.000", h.Long);

        OrderDenied denied = Assert.Single(add.Events.OfType<OrderDenied>());
        Assert.StartsWith("INSUFFICIENT_MARGIN: 2500", denied.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_position_cap_does_not_keep_a_leg_open()
    {
        using Hedged h = new(longLeg: "1.000", shortLeg: "1.000", new RiskLimits { MaxOpenPositionsPerInstrument = 2 });

        Order close = h.Submit(OrderSide.Sell, "1.000", h.Long);

        Assert.Empty(close.Events.OfType<OrderDenied>());
    }

    [Theory]
    [InlineData("1.000", "1.000")]
    [InlineData("2.000", "1.000")]
    public void Reducing_lets_a_leg_be_closed_and_trims_an_excess_to_it(string requested, string sent)
    {
        using Hedged h = new(longLeg: "1.000", shortLeg: "1.000");
        h.Harness.TradingRuntime.OrderPolicy.SetTradingState(TradingState.Reducing);

        Order close = h.Submit(OrderSide.Sell, requested, h.Long);

        Assert.Empty(close.Events.OfType<OrderDenied>());
        Assert.Equal(Quantity.Parse(sent), close.Quantity);
    }

    [Fact]
    public void Reducing_refuses_an_addition_to_a_leg_although_the_net_position_points_the_other_way()
    {
        using Hedged h = new(longLeg: "1.000", shortLeg: "3.000");
        h.Harness.TradingRuntime.OrderPolicy.SetTradingState(TradingState.Reducing);

        Order add = h.Submit(OrderSide.Buy, "1.000", h.Long);

        OrderDenied denied = Assert.Single(add.Events.OfType<OrderDenied>());
        Assert.StartsWith("TRADING_REDUCING", denied.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_position_size_cap_does_not_keep_a_leg_open()
    {
        using Hedged h = new(longLeg: "1.000", shortLeg: "2.000", new RiskLimits
        {
            MaxPositionBase = new Dictionary<string, decimal> { [new MarketKey(new Symbol("BTCUSDT-PERP"), TestIds.Binance).Value] = 1m },
        });

        Order close = h.Submit(OrderSide.Sell, "1.000", h.Long);

        Assert.Empty(close.Events.OfType<OrderDenied>());
    }

    private sealed class Hedged : IDisposable
    {
        private readonly MarginAccount _account;
        private readonly CryptoPerpetual _instrument;
        private readonly ProbeStrategy _strategy;

        public Hedged(string longLeg, string shortLeg, RiskLimits? limits = null)
        {
            Harness = new TradingRuntimeHarness(new OrderPolicyConfig { Limits = limits ?? new RiskLimits() }, OmsType.Hedging);
            _instrument = new CryptoPerpetual(new InstrumentSpec
            {
                Id = new MarketKey(new Symbol("BTCUSDT-PERP"), TestIds.Binance),
                AssetClass = AssetClass.Crypto,
                InstrumentClass = InstrumentClass.Swap,
                QuoteCurrency = Currencies.USDT,
                BaseCurrency = Currencies.BTC,
                SettlementCurrency = Currencies.USDT,
                PricePrecision = 2,
                SizePrecision = 3,
                PriceIncrement = new Price(0.01m, 2),
                SizeIncrement = new Quantity(0.001m, 3),
                MarginInit = 0.05m,
                MarginMaint = 0.025m,
                MakerFee = 0m,
                TakerFee = 0m,
            });
            Harness.Cache.AddInstrument(_instrument);
            _account = new MarginAccount(TestEvents.MarginState(TestIds.BinanceAccount, (Currencies.USDT, 100_000m, 0m)));
            _account.SetDefaultLeverage(20m);
            Harness.Cache.AddAccount(_account);
            _strategy = Harness.StartWithStrategy();
            Harness.Cache.AddQuoteTick(new QuoteTick(_instrument.Id, new Price(50_000m, 2), new Price(50_000m, 2),
                new Quantity(100m, 3), new Quantity(100m, 3), TestOrders.T0, TestOrders.T0));

            Open(OrderSide.Buy, longLeg);
            Open(OrderSide.Sell, shortLeg);
        }

        public TradingRuntimeHarness Harness { get; }

        public Position Long => Harness.Cache.PositionsOpen().Single(p => p.Side == PositionSide.Long);

        public void Balance(decimal total, decimal locked) =>
            _account.Apply(TestEvents.MarginState(TestIds.BinanceAccount, (Currencies.USDT, total, locked)));

        public Order Submit(OrderSide side, string quantity, Position? position = null)
        {
            Order order = _strategy.Factory.Market(_instrument.Id, side, Quantity.Parse(quantity));
            _strategy.DoSubmit(order, position?.Id);
            return order;
        }

        public void Dispose() => Harness.Dispose();

        private void Open(OrderSide side, string quantity)
        {
            Order order = Submit(side, quantity);
            Harness.Accept(order);
            Harness.Client.EmitFilled(order, "T-" + side, quantity, "50000.00");
        }
    }
}
