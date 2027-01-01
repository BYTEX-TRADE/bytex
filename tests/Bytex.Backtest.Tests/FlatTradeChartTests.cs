using System.Xml.Linq;
using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class FlatTradeChartTests
{
    [Fact]
    public void A_trade_that_exactly_covers_fees_has_no_directional_bar()
    {
        using SimHarness sim = SimHarness.Perp(new SimOptions
        {
            StartingBalances = [new Money(1_000_000m, Currencies.USDT)],
            FeeModel = new FixedFeeModel(new Money(1m, Currencies.USDT)),
        });
        sim.Quote(1000, 100m, 100m)
            .At(2000, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(3000, 102m, 102m)
            .At(4000, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1m))))
            .Quote(5000, 102m, 102m)
            .Run();

        // One unit: (102 - 100) - 1 - 1 = 0 USDT.
        BacktestResult result = sim.Engine.GetResult();
        Assert.Equal(0m, Assert.Single(result.Positions).RealizedPnl.Amount);
        Assert.Equal(1, result.Trades.Breakeven);

        XDocument page = XDocument.Parse(TearsheetWriter.ToHtml(result));
        XElement chart = Assert.Single(page.Descendants("svg"), svg => (string?)svg.Attribute("class") == "chart bars");
        Assert.DoesNotContain(chart.Descendants("rect"), rect =>
            (string?)rect.Attribute("class") is "up" or "down" && (decimal?)rect.Attribute("height") > 0m);
    }
}
