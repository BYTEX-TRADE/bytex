using System.Globalization;
using Bytex.Core.Model.Data;
using Floorkeeper.Strategies.Payroll;

namespace Floorkeeper.Tests.Payroll;

public sealed class PayrollPlanTests
{
    // One check per line, with the default settings and a coin that trades in steps of 0.0001.
    //   given: guard (1 is on), coin, price, cash, wages left, the wage due within two days
    //   then:  cushion, cash needed, order (above zero buys coin, below zero sells it)
    private const string _checks = """
        first check                 | 1 35.7965 4171.33 1281.278283  120000 0     | 1.252514 94498.345401 -22.3919
        sell more                   | 1 13.4046 3829.72 94271.435303 120000 0     | 1.212539 99295.371714 -1.3145
        close to a payday           | 1 12.0901 3805.09 99275.676645 120000 10000 | 1.209897 99612.412583 -0.0887
        buy back                    | 1 5.6420  1862.60 16455.241174 20000  0     | 1.347151 13856.987204 1.3921
        buy with all of the cash    | 1 100     1000.00 30000        40000  0     | 3.245    0            29.3530
        no buying before a payday   | 1 5.6420  1862.60 16455.241174 20000  10000 | 1.347151 13856.987204 0
        last payday                 | 1 8.6674  2677.98 -0.803974    10000  10000 | 2.316390 10200        -3.8168
        enough cash                 | 1 13.4046 4348.03 94271.435303 120000 0     | 1.270321 92361.528965 0
        just inside the sell band   | 1 13.4046 4120.00 94271.435303 120000 0     | 1.244899 95412.066601 0
        just outside the sell band  | 1 13.4046 4110.00 94271.435303 120000 0     | 1.243785 95545.844509 -0.3107
        just inside the rebuy band  | 1 5.6420  1750.00 16455.241174 20000  0     | 1.315450 14491.005826 0
        just outside the rebuy band | 1 5.6420  1760.00 16455.241174 20000  0     | 1.318265 14434.698666 1.1457
        no cash, small gap          | 1 10      2039.08 0            10000  0     | 2.035002 49.9816      0
        cash below zero, small gap  | 1 10      2039.08 -1           10000  0     | 2.034902 50.9816      -0.0256
        nothing left to sell        | 1 0       1000.00 5000         10000  0     | 0.5      10200        0
        less than a step stays      | 1 1.00005 1000.00 0            10000  10000 | 0.099805 10200        -1
        no guard, payday            | 0 35.7965 3790.00 1281.278283  120000 10000 | -        10200        -2.3580
        no guard, coin runs out     | 0 1       1000.00 0            10000  10000 | -        10200        -1
        no guard, not yet due       | 0 35.7965 3790.00 1281.278283  120000 0     | -        0            0
        no guard, spare cash        | 0 5.6420  1862.60 16455.241174 20000  0     | -        0            0
        no guard, cash below zero   | 0 10      2246.08 -0.2         80000  0     | -        0            -0.0001
        """;

    public static TheoryData<string> Rows() => new(_checks.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(row => row.Trim()));

    [Theory]
    [MemberData(nameof(Rows))]
    public void Decides_like_the_worked_example(string row)
    {
        string[] parts = row.Split('|');
        decimal[] given = Numbers(parts[1]);
        decimal[] then = Numbers(parts[2].Replace(" - ", " 0 ", StringComparison.Ordinal));
        PayrollView view = new(Coin: given[1], Close: given[2], Cash: given[3], WagesLeft: given[4], DueWithin48Hours: given[5]);
        PayrollGuardConfig rules = new() { Bars = CandleSeries.Parse(SyntheticMarket.SpotBars), Wage = 10_000m, Months = 12, Guard = given[0] == 1m };

        PayrollOrder decided = PayrollPlan.Decide(view, rules, step: 0.0001m);

        Assert.Equal(then[2], decided.Order);
        Assert.Equal(then[1], decided.Needed, precision: 6);
        Assert.Equal(then[0], decided.Cushion ?? 0m, precision: 6);
        Assert.Equal(rules.Guard, decided.Cushion is not null);
    }

    private static decimal[] Numbers(string cells) =>
        [.. cells.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(cell => decimal.Parse(cell, CultureInfo.InvariantCulture))];
}
