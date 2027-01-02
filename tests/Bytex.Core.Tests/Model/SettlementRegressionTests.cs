using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using static Bytex.Core.Tests.Model.ModelFixtures;

namespace Bytex.Core.Tests.Model;

public class SettlementRegressionTests
{
    private static AccountState Initial() =>
        new(ModelFixtures.Account, AccountType.Margin, Currencies.USDT, true, [AccountBalance.Unlocked(Usdt("1000"))],
            [new MarginBalance(Usdt("10"), Usdt("5"), EthPerp().Id)], new Dictionary<string, string>(), Id(300), T0, T0);

    [Fact]
    public void Inverse_return_uses_the_coin_value_at_entry()
    {
        var instrument = XbtUsdInverse();
        Position position = new(instrument, Fill(instrument, OrderSide.Buy, "1000", "10000", "entry"));
        position.Apply(Fill(instrument, OrderSide.Sell, "1000", "20000", "exit"));
        Assert.Equal(0.05m, position.RealizedPnl.Amount);
        Assert.Equal(0.5m, position.RealizedReturn);
    }

    [Fact]
    public void Inverse_entry_and_exit_are_weighted_by_reciprocal_price()
    {
        var instrument = XbtUsdInverse();
        Position position = new(instrument, Fill(instrument, OrderSide.Buy, "1000", "10000", "a"));
        position.Apply(Fill(instrument, OrderSide.Buy, "2000", "20000", "b"));
        Assert.Equal(15000m, position.AvgPxOpen);
        Assert.Equal(0.1m, position.UnrealizedPnl(Price.Parse("30000")).Amount);
        position.Apply(Fill(instrument, OrderSide.Sell, "1000", "20000", "c"));
        position.Apply(Fill(instrument, OrderSide.Sell, "2000", "40000", "d"));
        Assert.Equal(30000m, position.AvgPxClose);
        Assert.Equal(0.1m, position.RealizedPnl.Amount);
    }

    [Fact]
    public void An_implicit_inverse_settlement_matches_the_base_coin()
    {
        CryptoPerpetual inverse = new(XbtUsdInverseSpec() with { SettlementCurrency = null });
        Assert.Equal(Currencies.BTC, inverse.SettlementCurrency);
        Assert.Equal(Currencies.USDT, BtcUsdt().SettlementCurrency);
        Assert.Equal(Currencies.USD, new CryptoPerpetual(XbtUsdInverseSpec() with { SettlementCurrency = Currencies.USD }).SettlementCurrency);
    }

    [Fact]
    public void Entry_fees_are_measured_against_the_current_peak()
    {
        var instrument = EthPerp();
        Position position = new(instrument, Fill(instrument, OrderSide.Sell, "1", "2000", "a", Usdt("2")));
        Assert.Equal(-0.001m, position.RealizedReturn);
        position.Apply(Fill(instrument, OrderSide.Sell, "2", "2000", "b", Usdt("4")));
        Assert.Equal(-0.001m, position.RealizedReturn);
    }

    [Fact]
    public void Multiplied_cash_trades_conserve_both_legs_and_match_the_sell_lock()
    {
        CashAccount cash = new(Initial() with { AccountType = AccountType.Cash, Margins = [] });
        CurrencyPair pair = new(BtcUsdtSpec() with { Multiplier = new Quantity(10m, 0) });
        OrderFilled sell = Fill(pair, OrderSide.Sell, "2", "100", "s");
        var debit = cash.CalculatePnls(pair, sell, null);
        var credit = cash.CalculatePnls(pair, Fill(pair, OrderSide.Buy, "2", "100", "b"), null);
        Assert.Equal(Money.Parse("-20 BTC"), debit[0]);
        Assert.Equal(Usdt("2000"), debit[1]);
        Assert.Equal(-debit[0], cash.CalculateBalanceLocked(pair, OrderSide.Sell, sell.LastQty, sell.LastPx));
        Assert.Equal(-debit[0], credit[0]);
        Assert.Equal(-debit[1], credit[1]);
    }

    [Theory]
    [InlineData(OrderSide.Buy, OrderSide.Sell, "0.00000938")]
    [InlineData(OrderSide.Sell, OrderSide.Buy, "-0.00000938")]
    public void Inverse_half_satoshis_round_once(OrderSide entry, OrderSide exit, string expected)
    {
        var instrument = XbtUsdInverse();
        Assert.Equal(0.00023438m, instrument.NotionalValue(Quantity.Parse("18"), Price.Parse("76800")).Amount);
        Assert.Equal(0.00007812m, instrument.NotionalValue(Quantity.Parse("9"), Price.Parse("115200")).Amount);
        Position position = new(instrument, Fill(instrument, entry, "18", "76800", "a"));
        Assert.Equal(D(expected), position.UnrealizedPnl(Price.Parse("80000")).Amount);
        position.Apply(Fill(instrument, exit, "18", "80000", "b"));
        Assert.Equal(D(expected), position.RealizedPnl.Amount);
    }

    [Fact]
    public void Split_exits_preserve_fractional_cents_until_settlement()
    {
        Equity instrument = new(EsFutureSpec() with { Multiplier = null, PriceIncrement = Price.Parse("0.01") });
        Position position = new(instrument, Fill(instrument, OrderSide.Buy, "1", "100", "a"));
        position.Apply(Fill(instrument, OrderSide.Buy, "1", "100.01", "b"));
        position.Apply(Fill(instrument, OrderSide.Sell, "1", "100", "c"));
        Assert.Equal(0m, position.RealizedPnl.Amount);
        position.Apply(Fill(instrument, OrderSide.Sell, "1", "100", "d"));
        Assert.Equal(-0.01m, position.RealizedPnl.Amount);
    }

    [Fact]
    public void Negative_prices_preserve_fee_direction_and_positive_margin()
    {
        CryptoPerpetual instrument = new(EthPerpSpec() with { MakerFee = -0.0002m });
        Quantity size = Quantity.Parse("2");
        Price price = Price.Parse("-100");
        Assert.Equal(0.1m, instrument.CalculateCommission(size, price, LiquiditySide.Taker).Amount);
        Assert.Equal(-0.04m, instrument.CalculateCommission(size, price, LiquiditySide.Maker).Amount);
        Assert.Equal(10m, instrument.CalculateInitialMargin(size, price).Amount);
        Assert.Equal(5m, instrument.CalculateMaintenanceMargin(size, price).Amount);
        MarginRequest request = new(instrument, size, price, 10m);
        foreach (var model in Models())
        {
            Assert.Equal(20m, model.Initial(request).Amount);
            Assert.Equal(5m, model.Maintenance(request).Amount);
        }
    }

    private static IMarginModel[] Models() =>
        [RateMarginModel.Default, new TieredMarginModel([new MarginTier(0m, 0.05m, 0.025m)])];

    [Fact]
    public void Fine_partial_fills_never_round_live_exposure_to_zero()
    {
        var instrument = EthPerp();
        Position position = new(instrument, Fill(instrument, OrderSide.Buy, "1.000", "100", "a"));
        position.Apply(Fill(instrument, OrderSide.Sell, "0.9996", "101", "b"));
        Assert.Equal(0.0004m, position.Quantity.Value);
        Assert.Equal(0.9996m, position.SellQuantity.Value);
        Assert.Equal(0.0004m, position.UnrealizedPnl(Price.Parse("101")).Amount);
        position.Apply(Fill(instrument, OrderSide.Buy, "1", "100", "c"));
        Assert.Equal(1.0004m, position.PeakQuantity.Value);
    }

    [Fact]
    public void Fractional_tick_and_lot_comparisons_precede_division()
    {
        CurrencyPair pair = new(BtcUsdtSpec() with { PriceIncrement = Price.Parse("0.25"), SizeIncrement = Quantity.Parse("0.25") });
        const decimal belowHalf = 4500.3749999999999999999999999m;
        Assert.Equal(4500.25m, pair.MakePrice(belowHalf).Value);
        Assert.Equal(-4500.25m, pair.MakePrice(-belowHalf).Value);
        Assert.Equal(4500.5m, pair.MakePrice(4500.375m).Value);
        Assert.Equal(4500m, pair.MakePrice(4500.125m).Value);
        Assert.Equal(4500.25m, pair.MakeQuantity(belowHalf, false).Value);
        Assert.Equal(4500.25m, pair.MakeQuantity(4500.4999999999999999999999999m).Value);
    }

    [Fact]
    public void A_rejected_leverage_report_changes_no_balances_margins_or_history()
    {
        AccountState first = Initial();
        MarginAccount account = new(first);
        var invalid = first with
        {
            Balances = [AccountBalance.Unlocked(Usdt("1"))],
            Margins = [],
            DefaultLeverage = 3m,
            Leverages = new Dictionary<MarketKey, decimal> { [EthPerp().Id] = 2m, [BtcUsdt().Id] = 0.5m },
        };
        Assert.Throws<ArgumentOutOfRangeException>(() => account.Apply(invalid));
        Assert.Throws<ArgumentOutOfRangeException>(() => account.Apply(invalid with { DefaultLeverage = -1m, Leverages = null }));
        Assert.Same(first, Assert.Single(account.Events));
        Assert.Equal(Usdt("1000"), account.BalanceTotal(Currencies.USDT));
        Assert.Single(account.Margins);
        Assert.Empty(account.Leverages);
        Assert.Equal(1m, account.DefaultLeverage);
    }

    [Fact]
    public void A_fresh_margin_snapshot_releases_closed_markets()
    {
        var first = Initial();
        MarginAccount account = new(first);
        Assert.Single(account.Margins);
        account.Apply(first with { Margins = [] });
        Assert.Empty(account.Margins);
    }

    [Fact]
    public void Money_preserves_the_finer_scale_in_either_operand_order()
    {
        Money coarse = Money.Parse("1 USD");
        Money fine = new(0.004m, new Currency("USD", 3, 840, "USD", CurrencyType.Fiat));
        Assert.Equal(1.004m, (coarse + fine).Amount);
        Assert.Equal(fine + coarse, coarse + fine);
        Assert.Equal(0.996m, (coarse - fine).Amount);
        Assert.Equal(fine - coarse, -(coarse - fine));
    }

    [Fact]
    public void Negative_entry_prices_do_not_invert_the_sign_of_return()
    {
        var instrument = EsFuture();
        Position position = new(instrument, Fill(instrument, OrderSide.Buy, "2", "-20", "a"));
        position.Apply(Fill(instrument, OrderSide.Sell, "2", "-10", "b"));
        Assert.Equal(1000m, position.RealizedPnl.Amount);
        Assert.Equal(0.5m, position.RealizedReturn);
    }

    [Fact]
    public void The_initial_requirement_rounds_the_exact_leverage_share()
    {
        MarginRequest request = new(EsFuture(), Quantity.Parse("1"), Price.Parse("2.0022"), 6m);
        foreach (var model in Models())
        {
            Assert.Equal(16.68m, model.Initial(request).Amount);
        }
    }

    [Fact]
    public void Default_leverage_rejects_subunit_property_assignments()
    {
        MarginAccount account = new(Initial()) { DefaultLeverage = 4m };
        Assert.Throws<ArgumentOutOfRangeException>(() => account.DefaultLeverage = 0.99m);
        Assert.Equal(4m, account.DefaultLeverage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Each_leg_has_its_own_exit_average(bool flip)
    {
        var instrument = EthPerp();
        Position position = new(instrument, Fill(instrument, OrderSide.Buy, "10", "2000", "a"));
        position.Apply(Fill(instrument, OrderSide.Sell, flip ? "15" : "10", "2100", "b"));
        if (!flip)
        {
            position.Apply(Fill(instrument, OrderSide.Sell, "5", "2100", "c"));
        }

        Assert.Null(position.AvgPxClose);
        position.Apply(Fill(instrument, OrderSide.Buy, "2", "2040", "d"));
        position.Apply(Fill(instrument, OrderSide.Buy, "3", "1990", "e"));
        Assert.Equal(2010m, position.AvgPxClose);
        Assert.Equal(1450m, position.RealizedPnl.Amount);
    }

    [Fact]
    public void Self_trade_legs_are_distinct_but_retransmission_is_idempotent()
    {
        var instrument = EthPerp();
        Position position = new(instrument, Fill(instrument, OrderSide.Buy, "10", "2000", "a"));
        var buy = Fill(instrument, OrderSide.Buy, "2", "2000", "match", Usdt("1"), clientOrderId: "B");
        var sell = Fill(instrument, OrderSide.Sell, "2", "2000", "match", Usdt("1"), clientOrderId: "S");
        position.Apply(buy);
        position.Apply(sell);
        position.Apply(buy);
        position.Apply(sell);
        Assert.Equal(10m, position.SignedQuantity);
        Assert.Equal(-2m, position.RealizedPnl.Amount);
        Assert.Equal(3, position.EventCount);
    }

    [Fact]
    public void Lowercase_balance_codes_resolve_to_the_registered_currency()
    {
        Assert.Same(Currencies.USDT, Money.Parse("1000000 usdt").Currency);
        Assert.Equal(Usdt("1000001"), Money.Parse("1000000 usdt") + Usdt("1"));
        Assert.Equal(1.12m, Money.Parse("1.125 uSd").Amount);
    }
}
