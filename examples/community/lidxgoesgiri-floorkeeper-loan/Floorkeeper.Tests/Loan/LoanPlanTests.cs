using System.Globalization;
using Bytex.Core.Model.Data;
using Floorkeeper.Strategies.Loan;

namespace Floorkeeper.Tests.Loan;

public sealed class LoanPlanTests
{
    // One check per line, with the default settings, a liquidation limit of 80% and an opening margin of 1%.
    //   given: coin, short, spot price, perpetual price, equity, funding of the last 24 hours, free margin, spot step, perpetual step
    //   then:  floor, cushion, wanted short, perpetual to sell, perpetual to buy, coin to sell
    private const string _checks = """
        first check             | 0.17507 0     114549.99 114491.60 10028.352803 0.00003355  9779.944020 0.00001 0.001 | 12532.392433 1.600195 0.065655   0.066 0   0
        add                     | 0.17507 0.066 110384.61 110338.70 9573.321778  0.00014892  9700        0.00001 0.001 | 12189.639868 1.585365 0.067902   0.002 0   0
        add again               | 0.17507 0.075 94594.00  94544.90  7915.537119  0.00018204  9600        0.00001 0.001 | 10806.293076 1.532493 0.076295   0.002 0   0
        inside both bands       | 0.17507 0.066 114176.92 114135.90 9969.270252  0.00003355  9700        0.00001 0.001 | 12524.603916 1.595975 0.066282   0     0   0
        funding too dear        | 612.55  273   22.10     21.22     6369.712270  -0.00933677 9000        0.01    1     | 8959.553412  1.510941 0          0     273 159.63
        too dear, no short      | 452.92  0     19.29     18.22     4974.550879  -0.00933677 9000        0.01    1     | 4702.844901  1.857775 0          0     0   47.68
        reduce                  | 311.99  47    12.06     12.054    2273.611629  -0.00073583 5000        0.01    1     | 1861.234714  2.021561 27.552428  0     19  0
        inside both bands, SOL  | 612.55  232   32.61     32.59     9937.369477  -0.00007785 9700        0.01    1     | 12547.357529 1.591989 234.088096 0     0   0
        loan paid off           | 1       0.5   100       100       120          0           50          0.01    0.1   | -25          -        0          0     0.5 0
        short capped at coin    | 1.0005  0     100       99        27.5         0           10          0.0001  0.001 | 90.6875      1.103239 1.0005     1.000 0   0
        no short is big enough  | 1.0005  0     100       100       10           0           10          0.0001  0.001 | 112.5625     0.888840 0          0     0   0.8434
        short as big as coin    | 2.13149 2.13  23980     23980     12352        0           2259        0.00001 0.001 | 48451.412750 1.054936 0          0     2.13 1.32206
        cushion wide open       | 10      4     100       100       900          0           500         0.01    0.1   | 125          8        0          0     4   0
        paid off, no short      | 1       0     100       100       120          0           50          0.01    0.1   | -25          -        0          0     0   0
        no margin, sell coin    | 1.02220 0.053 50767.36  50796.23  31743.473948 0.0003      0           0.00001 0.001 | 25188.651805 2.060229 0.069309   0     0   0.00933
        negative free margin    | 1.01287 0.010 52303.65  52311.54  32970.547064 0.000964    -58.901114  0.00001 0.001 | 25007.813639 2.118410 0.039005   0     0   0.01658
        margin just too small   | 1.02220 0.053 50767.36  50796.23  31743.473948 0.0003      16.76       0.00001 0.001 | 25188.651805 2.060229 0.069309   0     0   0.00933
        margin just enough      | 1.02220 0.053 50767.36  50796.23  31743.473948 0.0003      17.28       0.00001 0.001 | 25188.651805 2.060229 0.069309   0.017 0   0
        coin gone, short left   | 0       0.010 50000     50000     -1000        0           -1000       0.00001 0.001 | 1250         0        0          0     0.010 0
        coin gone, tiny short   | 0       0.001 50000     50000     -1000        0           -1000       0.00001 0.001 | 1250         0        0          0     0.001 0
        """;

    public static TheoryData<string> Rows() => new(_checks.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(row => row.Trim()));

    [Theory]
    [MemberData(nameof(Rows))]
    public void Decides_like_the_worked_example(string row)
    {
        string[] parts = row.Split('|');
        decimal[] given = Numbers(parts[1]);
        decimal[] then = Numbers(parts[2].Replace(" - ", " 0 ", StringComparison.Ordinal));
        LoanView view = new(Coin: given[0], Short: given[1], SpotClose: given[2], PerpClose: given[3], Equity: given[4], Funding24h: given[5], FreeMargin: given[6]);
        LoanMarket market = new(LiquidationLtv: 0.80m, SpotStep: given[7], PerpStep: given[8], PerpMarginRate: 0.01m);

        LoanOrders orders = LoanPlan.Decide(view, Settings(), market);

        Assert.Equal((then[3], then[4], then[5]), (orders.SellPerp, orders.BuyPerp, orders.SellCoin));
        Assert.Equal(then[0], orders.Floor, precision: 6);
        Assert.Equal(then[1], orders.Cushion ?? 0m, precision: 6);
        Assert.Equal(parts[2].Contains(" - ", StringComparison.Ordinal), orders.Cushion is null);
        Assert.Equal(then[2], orders.Target, precision: 6);
    }

    [Fact]
    public void A_held_short_says_how_much_margin_it_needed()
    {
        LoanView view = new(Coin: 1.02220m, Short: 0.053m, SpotClose: 50767.36m, PerpClose: 50796.23m, Equity: 31743.473948m, Funding24h: 0.0003m, FreeMargin: 16.76m);
        LoanMarket market = new(LiquidationLtv: 0.80m, SpotStep: 0.00001m, PerpStep: 0.001m, PerpMarginRate: 0.01m);

        // Twice the margin of 0.017 at 50,796.23.
        Assert.Equal(17.2707182m, LoanPlan.Decide(view, Settings(), market).HeldForMargin);
        Assert.Null(LoanPlan.Decide(view with { FreeMargin = 17.28m }, Settings(), market).HeldForMargin);
    }

    private static decimal[] Numbers(string cells) =>
        [.. cells.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(cell => decimal.Parse(cell, CultureInfo.InvariantCulture))];

    private static LoanGuardConfig Settings() => new()
    {
        SpotBars = CandleSeries.Parse(SyntheticMarket.SpotBars),
        PerpBars = CandleSeries.Parse(SyntheticMarket.PerpBars),
    };
}
