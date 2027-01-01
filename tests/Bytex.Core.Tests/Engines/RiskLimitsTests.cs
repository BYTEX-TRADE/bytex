using System.Text.Json;
using Bytex.Core.Engines;
using Bytex.Core.TradingRuntime;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Timing;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// Why: a host sets a node's limits from three places - the node's JSON configuration, the control channel while it
// runs, and a command line - and all three have to mean the same thing. So a limit is written and read as the text a
// person would type, the whole set travels as one value a host can send back, and the engine takes a new set without
// forgetting what the period has already lost.
public class RiskLimitsTests
{
    [Theory]
    [InlineData("1000 USDT")]
    [InlineData("1000.50 USDT")]
    [InlineData("0.5 BTC")]
    public void An_amount_is_written_back_as_the_money_it_is(string text)
    {
        RiskLimit limit = RiskLimit.Parse(text);

        Assert.Equal(Money.Parse(text).ToString(), limit.ToString());
        Assert.Equal(limit, RiskLimit.Parse(limit.ToString()));
    }

    [Theory]
    [InlineData("2%", "2%")]
    [InlineData(" 2.5 % ", "2.5%")]
    [InlineData("50%", "50%")]
    public void A_share_of_equity_is_written_back_as_a_percentage(string text, string expected)
    {
        RiskLimit limit = RiskLimit.Parse(text);

        Assert.Equal(expected, limit.ToString());
        Assert.Equal(limit, RiskLimit.Parse(limit.ToString()));
    }

    [Theory]
    [InlineData("1000")]
    [InlineData("USDT")]
    [InlineData("%")]
    [InlineData("-5%")]
    [InlineData("0%")]
    [InlineData("0 USDT")]
    [InlineData("-1000 USDT")]
    public void What_is_not_a_limit_is_refused_rather_than_read_as_something_else(string text)
    {
        Assert.False(RiskLimit.TryParse(text, out RiskLimit? limit));
        Assert.Null(limit);
    }

    [Fact]
    public void An_amount_and_a_share_of_equity_are_told_apart()
    {
        RiskLimit amount = RiskLimit.Parse("1000 USDT");
        RiskLimit share = RiskLimit.Parse("2%");
        Money equity = new(50_000m, Currencies.USDT);

        Assert.Equal(new Money(1_000m, Currencies.USDT), amount.In(Currencies.USDT, equity));
        Assert.Null(amount.In(Currencies.BTC, equity));
        Assert.Equal(new Money(1_000m, Currencies.USDT), share.In(Currencies.USDT, equity));
        Assert.Null(share.In(Currencies.USDT, null));
    }

    [Fact]
    public void The_limits_of_a_node_survive_the_round_trip_through_its_configuration()
    {
        // What a host writes in a node's JSON, as the documentation shows it.
        const string json = """
            {
              "limits": {
                "maxLossPerPeriod": "1000 USDT",
                "lossPeriod": "06:00:00",
                "maxExposure": "50%",
                "maxOpenPositionsPerInstrument": 1,
                "maxOpenPositions": 5,
                "maxWorkingOrdersPerInstrument": 10,
                "maxWorkingOrders": 50
              }
            }
            """;

        OrderPolicyConfig config = JsonSerializer.Deserialize<OrderPolicyConfig>(json, BytexJson.Options)!;

        Assert.Equal(new Money(1_000m, Currencies.USDT), config.Limits.MaxLossPerPeriod!.Amount);
        Assert.Equal(TimeSpan.FromHours(6), config.Limits.LossPeriod);
        Assert.Equal(50m, config.Limits.MaxExposure!.Percent);
        Assert.Equal(1, config.Limits.MaxOpenPositionsPerInstrument);
        Assert.Equal(5, config.Limits.MaxOpenPositions);
        Assert.Equal(10, config.Limits.MaxWorkingOrdersPerInstrument);
        Assert.Equal(50, config.Limits.MaxWorkingOrders);

        // And back out again, because a host reads a node's limits before it changes one of them.
        RiskLimits again = JsonSerializer.Deserialize<RiskLimits>(JsonSerializer.Serialize(config.Limits, BytexJson.Options), BytexJson.Options)!;
        Assert.Equal(config.Limits, again);
    }

    [Fact]
    public void A_tradingRuntime_carries_the_limits_its_configuration_names()
    {
        RiskLimits limits = new() { MaxWorkingOrders = 3, MaxLossPerPeriod = RiskLimit.Parse("1000 USDT") };

        using Core.TradingRuntime.TradingRuntime tradingRuntime = new(new TradingRuntimeConfig { OrderPolicy = new OrderPolicyConfig { Limits = limits } }, new TestClock(TestOrders.T0));

        Assert.Equal(limits, tradingRuntime.OrderPolicy.Limits);
    }

    [Fact]
    public void Nothing_is_enforced_until_something_is_set()
    {
        RiskLimits limits = new();

        Assert.True(limits.IsEmpty);
        Assert.False((limits with { MaxWorkingOrders = 1 }).IsEmpty);
        Assert.False((limits with { MaxLossPerPeriod = RiskLimit.Parse("1 USDT") }).IsEmpty);
        Assert.True((limits with { LossPeriod = TimeSpan.FromHours(1) }).IsEmpty, "a window with no limit in it enforces nothing");
    }

    [Fact]
    public void An_engine_takes_new_limits_while_it_runs()
    {
        RiskHarness h = new();
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 1_000_000m, 0m))));
        h.AddAccepted(TestOrders.Limit("O-RESTING", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));

        h.Submit(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));
        Assert.Single(h.Forwarded);

        h.Engine.SetLimits(new RiskLimits { MaxWorkingOrders = 1 });
        h.Submit(TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));

        Assert.Single(h.Forwarded);
        Assert.StartsWith("ORDER_CAP", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
        Assert.Equal(1, h.Engine.Limits.MaxWorkingOrders);
    }

    [Fact]
    public void A_limit_set_during_a_period_is_measured_against_the_whole_of_it()
    {
        // The account lost 1,200 with no limit in force. A limit set after that is about this period, and this period
        // has lost the 1,200: a host that sets a limit at noon does not get a fresh day out of it.
        RiskHarness h = new();
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 1_000_000m, 0m))));
        h.Submit(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));
        Lose(h, 1_200m);

        h.Engine.SetLimits(new RiskLimits { MaxLossPerPeriod = RiskLimit.Parse("1000 USDT") });
        h.Submit(TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));

        Assert.StartsWith("LOSS_LIMIT", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(7 * 24, 0)]
    [InlineData(24, 18)]
    public void Moving_the_loss_window_does_not_forget_what_has_been_lost_in_it(int periodHours, int resetHours)
    {
        // A host that widens the window, or moves its reset past the time of day it is now, has not undone the loss.
        RiskHarness h = new(new OrderPolicyConfig { Limits = new RiskLimits { MaxLossPerPeriod = RiskLimit.Parse("1000 USDT"), OnLossLimit = LossLimitBreach.DenyAdds } });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 1_000_000m, 0m))));
        h.Submit(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));
        Lose(h, 1_200m);
        h.Submit(TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));
        Assert.Single(h.Denied);

        h.Engine.SetLimits(h.Engine.Limits with { LossPeriod = TimeSpan.FromHours(periodHours), LossReset = TimeSpan.FromHours(resetHours) });
        h.Submit(TestOrders.Limit("O-3", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));

        Assert.Equal(2, h.Denied.Count);
        Assert.All(h.Denied, denied => Assert.StartsWith("LOSS_LIMIT", denied.Reason, StringComparison.Ordinal));
    }

    [Fact]
    public void Widening_the_loss_window_and_putting_it_back_keeps_what_was_lost()
    {
        RiskHarness h = new(new OrderPolicyConfig { Limits = new RiskLimits { MaxLossPerPeriod = RiskLimit.Parse("1000 USDT"), OnLossLimit = LossLimitBreach.DenyAdds } });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 1_000_000m, 0m))));
        h.Submit(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));
        Lose(h, 1_200m);
        RiskLimits daily = h.Engine.Limits;

        h.Engine.SetLimits(daily with { LossPeriod = TimeSpan.FromDays(7) });
        h.Submit(TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));
        h.Engine.SetLimits(daily);
        h.Submit(TestOrders.Limit("O-3", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));

        Assert.Equal(2, h.Denied.Count);
    }

    [Fact]
    public void Moving_the_reset_later_in_the_same_day_keeps_what_was_lost()
    {
        RiskHarness h = new(new OrderPolicyConfig { Limits = new RiskLimits { MaxLossPerPeriod = RiskLimit.Parse("1000 USDT"), OnLossLimit = LossLimitBreach.DenyAdds } });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 1_000_000m, 0m))));
        h.Clock.SetTime(UnixNanos.Parse("2024-01-01T10:00:00Z"));
        h.Submit(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));
        Lose(h, 1_200m);
        h.Clock.SetTime(UnixNanos.Parse("2024-01-01T12:00:00Z"));

        h.Engine.SetLimits(h.Engine.Limits with { LossReset = TimeSpan.FromHours(8) });
        h.Submit(TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));

        Assert.Single(h.Denied);
    }

    [Fact]
    public void A_window_that_opens_after_a_reset_move_is_not_charged_with_the_one_before()
    {
        RiskHarness h = new(new OrderPolicyConfig { Limits = new RiskLimits { MaxLossPerPeriod = RiskLimit.Parse("1000 USDT"), OnLossLimit = LossLimitBreach.DenyAdds } });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 1_000_000m, 0m))));
        h.Clock.SetTime(UnixNanos.Parse("2024-01-01T09:00:00Z"));
        h.Submit(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));
        Lose(h, 900m);
        h.Clock.SetTime(UnixNanos.Parse("2024-01-01T10:00:00Z"));
        h.Engine.SetLimits(h.Engine.Limits with { LossReset = TimeSpan.FromHours(12) });
        h.Submit(TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));

        h.Clock.SetTime(UnixNanos.Parse("2024-01-01T13:00:00Z"));
        Lose(h, 200m, "P-2");
        h.Submit(TestOrders.Limit("O-3", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));

        Assert.Empty(h.Denied);
    }

    [Fact]
    public void Narrowing_the_loss_window_does_not_charge_it_with_what_was_lost_before_it_opened()
    {
        RiskHarness h = new(new OrderPolicyConfig { Limits = new RiskLimits { MaxLossPerPeriod = RiskLimit.Parse("5000 USDT"), LossPeriod = TimeSpan.FromDays(7) } });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 1_000_000m, 0m))));
        h.Submit(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));
        Lose(h, 3_000m);
        h.Clock.SetTime(UnixNanos.Parse("2024-01-02T12:00:00Z"));

        h.Engine.SetLimits(new RiskLimits { MaxLossPerPeriod = RiskLimit.Parse("1000 USDT") });
        h.Submit(TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));

        Assert.Empty(h.Denied);
    }

    [Fact]
    public void A_reset_engine_enforces_what_the_node_was_built_with_again()
    {
        // A reset puts a component back to how it was created, so the limits a host had set over the channel go with
        // it: what the node was configured with is what it enforces again.
        RiskHarness h = new(new OrderPolicyConfig { Limits = new RiskLimits { MaxWorkingOrders = 5 } });
        h.Engine.SetLimits(new RiskLimits { MaxWorkingOrders = 1 });
        Assert.Equal(1, h.Engine.Limits.MaxWorkingOrders);

        h.Engine.Reset();

        Assert.Equal(5, h.Engine.Limits.MaxWorkingOrders);
    }

    /// <summary>A position opened and closed at a worse price, which is the only way a realised loss comes about.</summary>
    private static void Lose(RiskHarness h, decimal amount, string positionId = "P-1")
    {
        Instrument instrument = TestInstruments.BtcUsdt();
        MarketOrder opening = TestOrders.Market("O-OPEN-" + positionId, instrument.Id, OrderSide.Buy, "1.000");
        MarketOrder closing = TestOrders.Market("O-CLOSE-" + positionId, instrument.Id, OrderSide.Sell, "1.000");
        Position position = new(instrument, TestEvents.Filled(opening, "T-OPEN-" + positionId, "1.000", "50000.00", positionId: new PositionId(positionId)));
        position.Apply(TestEvents.Filled(closing, "T-CLOSE-" + positionId, "1.000", (50_000m - amount).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), positionId: new PositionId(positionId)));
        h.Cache.AddPosition(position);
    }
}
