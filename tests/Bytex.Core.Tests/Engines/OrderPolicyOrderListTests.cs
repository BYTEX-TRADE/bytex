using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// Why: an order list is a unit (a bracket must never reach the venue without its stop). One failing order
// denies every order of the list with the same reason, and nothing is forwarded.
public class OrderPolicyOrderListTests
{
    private static RiskHarness Harness(OrderPolicyConfig? config = null)
    {
        RiskHarness h = new(config);
        h.Cache.AddInstrument(TestInstruments.BtcUsdt(maxQuantity: Quantity.Parse("100.000")));
        return h;
    }

    [Fact]
    public void Valid_list_is_forwarded_as_one_command()
    {
        RiskHarness h = Harness();

        SubmitOrderList command = h.SubmitList(
            TestOrders.Market("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000"),
            TestOrders.StopMarket("O-2", TestIds.BtcUsdt, OrderSide.Sell, "1.000", "45000.00"),
            TestOrders.Limit("O-3", TestIds.BtcUsdt, OrderSide.Sell, "1.000", "55000.00"));

        Assert.Same(command, Assert.Single(h.Forwarded));
        Assert.Empty(h.Events);
    }

    [Fact]
    public void One_invalid_order_denies_every_order_of_the_list_with_that_reason()
    {
        RiskHarness h = Harness();

        h.SubmitList(
            TestOrders.Market("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000"),
            TestOrders.StopMarket("O-2", TestIds.BtcUsdt, OrderSide.Sell, "1.000", "45000.123"),
            TestOrders.Limit("O-3", TestIds.BtcUsdt, OrderSide.Sell, "1.000", "55000.00"));

        Assert.Empty(h.Forwarded);
        Assert.Equal(["O-1", "O-2", "O-3"], h.Denied.Select(d => d.ClientOrderId.Value));
        Assert.All(h.Denied, d => Assert.StartsWith("PRICE_PRECISION", d.Reason, StringComparison.Ordinal));
        Assert.Equal(3, h.Engine.DeniedCount);
    }

    [Fact]
    public void First_failing_order_determines_the_reason()
    {
        RiskHarness h = Harness();

        h.SubmitList(
            TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "100.001", "50000.00"),
            TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Sell, "1.000", "0.00"));

        Assert.All(h.Denied, d => Assert.StartsWith("QUANTITY_EXCEEDS_MAX", d.Reason, StringComparison.Ordinal));
    }

    [Fact]
    public void Order_for_an_unknown_instrument_denies_the_whole_list()
    {
        RiskHarness h = Harness();

        h.SubmitList(
            TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"),
            TestOrders.Limit("O-2", TestIds.EthUsdt, OrderSide.Buy, "1.000", "3000.00"));

        Assert.Empty(h.Forwarded);
        Assert.Equal(2, h.Denied.Count);
        Assert.All(h.Denied, d => Assert.Contains("bx-market:v2/BINANCE/ETHUSDT", d.Reason, StringComparison.Ordinal));
    }

    [Fact]
    public void Bypass_forwards_a_list_without_looking_at_it()
    {
        RiskHarness h = new(new OrderPolicyConfig { Bypass = true });

        SubmitOrderList command = h.SubmitList(TestOrders.Limit("O-1", TestIds.EthUsdt, OrderSide.Buy, "1.0001", "0.00"));

        Assert.Same(command, Assert.Single(h.Forwarded));
        Assert.Empty(h.Events);
    }

    [Theory]
    [InlineData(AccountType.Cash, true)]
    [InlineData(AccountType.Cash, false)]
    [InlineData(AccountType.Margin, true)]
    [InlineData(AccountType.Margin, false)]
    public void Mixed_precision_requirements_exceed_free_funds_in_either_order(AccountType accountType, bool fineFirst)
    {
        Currency fine = new("USDT", 3, 0, "Tether", CurrencyType.Crypto);
        Currency coarse = new("USDT", 2, 0, "Tether", CurrencyType.Crypto);
        RiskHarness h = new();
        h.Cache.AddInstrument(TestInstruments.Spot(TestIds.BtcUsdt, Currencies.BTC, fine, 2, 3));
        h.Cache.AddInstrument(TestInstruments.Spot(TestIds.EthUsdt, Currencies.ETH, coarse, 2, 3));

        // At 1x leverage the initial margin equals the cash requirement for the same legs.
        bool cash = accountType == AccountType.Cash;
        h.Cache.AddAccount(cash
            ? new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (coarse, 1.00m, 0m)))
            : new MarginAccount(TestEvents.MarginState(TestIds.BinanceAccount, (coarse, 1.00m, 0m))));
        Order small = TestOrders.Limit("O-S", TestIds.BtcUsdt, OrderSide.Buy, "0.004", "1.00");
        Order large = TestOrders.Limit("O-L", TestIds.EthUsdt, OrderSide.Buy, "1.000", "1.00");

        h.SubmitList(fineFirst ? [small, large] : [large, small]);

        Assert.Empty(h.Forwarded);
        Assert.Equal(2, h.Denied.Count);
        Assert.All(h.Denied, denial =>
        {
            Assert.StartsWith(cash ? "INSUFFICIENT_BALANCE" : "INSUFFICIENT_MARGIN", denial.Reason, StringComparison.Ordinal);
            Assert.Contains("1.004 USDT", denial.Reason, StringComparison.Ordinal);
            Assert.Contains("1.00 USDT free", denial.Reason, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Order_list_checks_cash_balance_and_initial_margin_cumulatively_across_its_orders()
    {
        RiskHarness cashHarness = Harness();
        cashHarness.Cache.AddAccount(new Bytex.Core.Model.Accounts.CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 10_000m, 0m))));

        cashHarness.SubmitList(
            TestOrders.Limit("O-C1", TestIds.BtcUsdt, OrderSide.Buy, "0.160", "50000.00"),
            TestOrders.Limit("O-C2", TestIds.BtcUsdt, OrderSide.Buy, "0.160", "50000.00"));

        Assert.Empty(cashHarness.Forwarded);
        Assert.Equal(2, cashHarness.Denied.Count);
        Assert.All(cashHarness.Denied, d => Assert.StartsWith("INSUFFICIENT_BALANCE", d.Reason, StringComparison.Ordinal));

        Bytex.Core.Model.Instruments.CryptoPerpetual perp = new(new Bytex.Core.Model.Instruments.InstrumentSpec
        {
            Id = new Bytex.Core.Model.Identifiers.MarketKey(new Bytex.Core.Model.Identifiers.Symbol("BTCUSDT-PERP"), TestIds.Binance),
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
        RiskHarness marginHarness = new();
        marginHarness.Cache.AddInstrument(perp);
        Bytex.Core.Model.Accounts.MarginAccount margin = new(TestEvents.MarginState(TestIds.BinanceAccount, (Currencies.USDT, 3_000m, 0m)));
        margin.SetDefaultLeverage(20m);
        marginHarness.Cache.AddAccount(margin);

        marginHarness.SubmitList(
            TestOrders.Limit("O-M1", perp.Id, OrderSide.Buy, "1.000", "50000.00"),
            TestOrders.Limit("O-M2", perp.Id, OrderSide.Buy, "1.000", "50000.00"));

        Assert.Empty(marginHarness.Forwarded);
        Assert.Equal(2, marginHarness.Denied.Count);
        Assert.All(marginHarness.Denied, d => Assert.StartsWith("INSUFFICIENT_MARGIN", d.Reason, StringComparison.Ordinal));
        Assert.Equal(1, marginHarness.Engine.MarginDeniedCount);
    }
}
