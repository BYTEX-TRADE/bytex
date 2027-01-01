using Bytex.Core.Engines;
using Bytex.Core.Messaging;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Xunit;

namespace Bytex.Core.Tests.Engines;

/// <summary>
/// A position built from several orders can be larger than the venue takes in one. Closing it has to be sent in parts.
/// </summary>
public class CloseAboveMaximumTests
{
    [Theory]
    [InlineData("2.500", null, "1.000,1.000,0.500")]
    [InlineData("2.000", null, "1.000,1.000")]
    [InlineData("0.800", null, "0.800")]
    [InlineData("2.100", "0.200", "1.000,0.900,0.200")]
    public void A_loss_flatten_closes_a_position_above_the_maximum_order_quantity(string held, string? minimum, string parts)
    {
        RiskHarness h = new(new OrderPolicyConfig
        {
            Limits = new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(new Money(100m, Currencies.USDT)), OnLossLimit = LossLimitBreach.Flatten },
        });
        var instrument = TestInstruments.BtcUsdt(
            minQuantity: minimum is null ? null : Quantity.Parse(minimum),
            maxQuantity: Quantity.Parse("1.000"));
        h.Cache.AddInstrument(instrument);
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 10_000m, 0m), (Currencies.BTC, 10m, 0m))));
        h.AddPosition(instrument, OrderSide.Buy, held, "50000.00", positionId: "P-OPEN");

        QuoteTick quote = new(TestIds.BtcUsdt, Price.Parse("48000.00"), Price.Parse("48000.00"), Quantity.Parse("1.000"), Quantity.Parse("1.000"), h.Clock.Timestamp, h.Clock.Timestamp);
        h.Cache.AddQuoteTick(quote);
        h.Bus.Publish(Topics.Quotes(TestIds.BtcUsdt), quote);

        Assert.Empty(h.Denied);
        Assert.Equal(parts.Split(',').Select(Quantity.Parse), h.Forwarded.OfType<SubmitOrder>().Select(c => c.Order.Quantity));
        Assert.Equal(1, h.Engine.LossLimitFlattenedCount);
    }

    [Fact]
    public void A_strategy_closes_a_position_above_the_maximum_order_quantity()
    {
        using TradingRuntimeHarness h = new();
        var instrument = TestInstruments.BtcUsdt(maxQuantity: Quantity.Parse("1.000"));
        h.Cache.AddInstrument(instrument);
        ProbeStrategy strategy = h.StartWithStrategy();
        foreach (string id in new[] { "O-1", "O-2", "O-3" })
        {
            Order entry = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"));
            strategy.DoSubmit(entry);
            h.Accept(entry);
            h.Client.EmitFilled(entry, "T-" + id, "1.000", "50000.00");
        }

        var position = Assert.Single(h.Cache.PositionsOpen());
        h.Client.Commands.Clear();
        strategy.DoClosePosition(position);

        Assert.Equal(["1.000", "1.000", "1.000"], h.Client.Received<SubmitOrder>().Select(s => s.Order.Quantity.ToString()));
    }
}
