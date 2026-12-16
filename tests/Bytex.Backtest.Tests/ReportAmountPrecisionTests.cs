using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

// Why: the two reports a person reads, summary.txt and the tearsheet, printed every amount to two decimal places. That
// is a cent in USD and nothing at all in BTC, which an inverse contract settles in: a 0.00046875 BTC gain was printed
// "+0.00" - a sign saying it gained, digits saying it did not - and an account that ended on 1.00046875 BTC "ended"
// on 1.00. The amounts are kept to the currency's own precision; the reports now print them to it, and never with
// fewer than the two places every amount was always printed with.
public sealed class ReportAmountPrecisionTests
{
    /// <summary>
    /// One long of 1 000 USD contracts from 50 000 to 51 200 on the inverse perpetual, with no fees. Both prices have
    /// a reciprocal that terminates, so the arithmetic is exact:
    ///   pnl = (1/50 000 - 1/51 200) * 1 000 = (0.00002 - 0.00001953125) * 1 000 = 0.00046875 BTC
    /// eight places, which is BTC's precision, on a starting balance of 1 BTC.
    /// </summary>
    private static BacktestResult InverseGain()
    {
        using SimHarness sim = SimHarness.For(TestInstruments.InversePerp(), new SimOptions
        {
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(1m, Currencies.BTC)],
            DefaultLeverage = 20m,
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.BTC)),
        });

        sim.Quote(1000, 50_000.0m, 50_000.0m, size: 1_000_000m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1_000m))))
            .Quote(2000, 51_200.0m, 51_200.0m, size: 1_000_000m)
            .At(2500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1_000m))))
            .Quote(3000, 51_200.0m, 51_200.0m, size: 1_000_000m)
            .Run();

        return sim.Engine.GetResult();
    }

    [Fact]
    public void The_scenario_gains_what_the_arithmetic_says()
    {
        CurrencyStatistics btc = InverseGain().Currencies.Single(c => c.Currency.Equals(Currencies.BTC));

        Assert.Equal(0.00046875m, btc.RealizedPnl);
        Assert.Equal(0.00046875m, btc.TotalPnl);
        Assert.Equal(1.00046875m, btc.EndingBalance);
        Assert.Equal(0m, btc.TotalCommissions);
    }

    [Fact]
    public void The_tearsheet_prints_a_btc_amount_to_btc_precision()
    {
        string html = TearsheetWriter.ToHtml(InverseGain());

        Assert.Contains(Card("Total P&amp;L", "+0.00046875"), html, StringComparison.Ordinal);
        Assert.Contains(Card("Realised", "+0.00046875"), html, StringComparison.Ordinal);
        Assert.Contains(Card("Start", "1.00"), html, StringComparison.Ordinal);
        Assert.Contains(Card("End", "1.00046875"), html, StringComparison.Ordinal);

        // The position's row, and the account's balance at the end.
        Assert.Contains("<td>+0.00046875 BTC</td>", html, StringComparison.Ordinal);
        Assert.Contains("<td>BTC</td><td>1.00046875</td>", html, StringComparison.Ordinal);

        Assert.DoesNotContain(Card("Total P&amp;L", "+0.00"), html, StringComparison.Ordinal);
        Assert.DoesNotContain("<td>+0.00 BTC</td>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void The_summary_prints_a_btc_amount_to_btc_precision()
    {
        string summary = InverseGain().Summary();

        // 0.00046875 / 1 * 100 = 0.046875%, a percentage and still printed to two places.
        Assert.Contains("[BTC] start 1.00  end 1.00046875  pnl 0.00046875 (0.05%)  realized 0.00046875  unrealized 0.00  fees 0.00", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void An_amount_whole_to_the_cent_still_prints_with_two_places()
    {
        // USDT keeps eight places too. The statistics scenario's figures are whole cents, so they print as they always
        // did rather than with six trailing zeros.
        using SimHarness sim = StatisticsScenario.Run();
        BacktestResult result = sim.Engine.GetResult();

        string html = TearsheetWriter.ToHtml(result);
        string summary = result.Summary();

        Assert.Contains(Card("Start", "1,000,000.00"), html, StringComparison.Ordinal);
        Assert.Contains("[USDT] start 1,000,000.00  end ", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("1,000,000.000", html, StringComparison.Ordinal);
    }

    private static string Card(string label, string value) =>
        "<span class=\"label\">" + label + "</span><span class=\"value\">" + value + "</span>";
}
