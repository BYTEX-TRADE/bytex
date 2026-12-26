using Bytex.Core.Model.Primitives;
using Xunit;

namespace HomemadeCalls.Tests;

/// <summary>
/// One ticket, struck at 100, that should hold 2 coins for every USDT above the strike and never more than 40. Every
/// expected figure is worked out by hand from that sentence.
/// </summary>
public class TicketTests
{
    private static Ticket Struck() => new("T", UnixNanos.Zero, strike: 100m, slope: 2m, mostCoins: 40m, stepSquared: 25m);

    [Theory]
    [InlineData(90, 0)] // below the strike: nothing
    [InlineData(100, 0)]
    [InlineData(110, 20)] // 2 x 10
    [InlineData(120, 40)] // the most it may hold
    [InlineData(130, 40)]
    public void The_payoff_calls_for_more_coins_the_higher_the_price(int price, int coins) =>
        Assert.Equal(coins, Struck().CoinsAt(price));

    [Theory]
    [InlineData(90, 0)]
    [InlineData(100, 0)]
    [InlineData(110, 100)] // 1/2 x 2 x 10 x 10
    [InlineData(120, 400)] // 1/2 x 2 x 20 x 20
    [InlineData(130, 800)] // 400, then 40 coins x 10
    public void The_payoff_is_what_those_coins_would_earn_on_the_way_up(int price, int payoff) =>
        Assert.Equal(payoff, Struck().Payoff(price));

    [Fact]
    public void A_swing_there_and_back_costs_the_slope_times_the_swing_squared()
    {
        Ticket ticket = Struck();

        // It holds nothing while the price rises to 110, so it has missed the 100 its payoff owes.
        Assert.Equal(100m, ticket.Premium(110m));

        // Buying at the same price changes what it holds, not what it is worth.
        ticket.Bought(20m, 110m, fee: 0m);
        Assert.Equal(100m, ticket.Premium(110m));

        // Back at the strike the payoff is nothing and the 20 coins have lost 200: 2 x 10 x 10.
        Assert.Equal(200m, ticket.Premium(100m));
        ticket.Sold(20m, 100m, fee: 0m);
        Assert.Equal(200m, ticket.Premium(100m));
        Assert.Equal(-200m, ticket.Cash);
        Assert.Equal(0m, ticket.Coins);
    }

    [Fact]
    public void Fees_are_part_of_the_premium()
    {
        Ticket ticket = Struck();
        ticket.Bought(20m, 110m, fee: 2.2m);
        ticket.Sold(20m, 100m, fee: 2m);

        Assert.Equal(204.2m, ticket.Premium(100m));
    }

    [Fact]
    public void Leaving_is_priced_at_the_rate_the_last_trade_paid()
    {
        Ticket ticket = Struck();
        Assert.Equal(0m, ticket.CostOfLeaving(110m));

        ticket.Bought(20m, 110m, fee: 2.2m); // 2.2 on 2,200 is a tenth of a percent

        Assert.Equal(2m, ticket.CostOfLeaving(100m)); // a tenth of a percent of 2,000

        ticket.Sold(10m, 100m, fee: 3m); // 3 on 1,000 is three tenths

        Assert.Equal(3m, ticket.CostOfLeaving(100m)); // three tenths of a percent of the 1,000 left
    }

    [Fact]
    public void Past_the_most_it_may_hold_a_rise_costs_nothing()
    {
        Ticket ticket = Struck();
        ticket.Bought(40m, 120m, fee: 0m);

        Assert.Equal(400m, ticket.Premium(120m));
        Assert.Equal(400m, ticket.Premium(500m));
    }

    [Fact]
    public void What_it_loses_is_never_more_than_its_premium()
    {
        Ticket ticket = Struck();
        ticket.Bought(20m, 110m, fee: 0m);

        foreach (decimal price in new[] { 0m, 50m, 99m, 105m, 118m, 140m })
        {
            decimal result = ticket.Cash + (ticket.Coins * price);
            Assert.True(-result <= ticket.Premium(price), $"at {price} it lost {-result} on a premium of {ticket.Premium(price)}");
        }
    }

    [Fact]
    public void It_is_due_a_trade_once_the_price_is_a_step_from_its_last_one()
    {
        Ticket ticket = Struck(); // a step of 5
        Assert.False(ticket.IsDue(104.99m));
        Assert.True(ticket.IsDue(105m));
        Assert.True(ticket.IsDue(95m));

        ticket.Hedged(105m);
        Assert.False(ticket.IsDue(105m));
        Assert.False(ticket.IsDue(100.01m));
        Assert.True(ticket.IsDue(100m));
    }
}
