using Bytex.Core.Model.Data;
using Floorkeeper.Strategies.Payroll;

namespace Floorkeeper.Tests.Payroll;

public sealed class PayrollGuardConfigTests
{
    private static readonly PayrollGuardConfig _default = new() { Bars = CandleSeries.Parse(SyntheticMarket.SpotBars), Wage = 10_000m, Months = 12 };

    public static TheoryData<string, PayrollGuardConfig> OutOfRange() => new()
    {
        { "wage", _default with { Wage = 0m } },
        { "months", _default with { Months = 0 } },
        { "openingShare", _default with { OpeningShare = -0.01m } },
        { "openingShare", _default with { OpeningShare = 1m } },
        { "worstDrop", _default with { WorstDrop = 0m } },
        { "worstDrop", _default with { WorstDrop = 1.01m } },
        { "safetyLine", _default with { SafetyLine = 0.99m } },
        { "checkEveryHours", _default with { CheckEveryHours = 0 } },
        { "checkEveryHours", _default with { CheckEveryHours = 5 } },
        { "checkEveryHours", _default with { CheckEveryHours = 48 } },
        { "sellBand", _default with { SellBand = 0m } },
        { "rebuyBand", _default with { RebuyBand = -0.01m } },
        { "feeReserve", _default with { FeeReserve = -0.001m } },
        { "feeReserve", _default with { FeeReserve = 0.05m } },
    };

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void A_setting_out_of_range_is_refused_by_name(string setting, PayrollGuardConfig config)
    {
        ArgumentException error = Assert.Throws<ArgumentException>(() => new PayrollGuard(config));

        Assert.StartsWith($"PayrollGuard: '{setting}'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>With a claim, an order that somebody has placed by hand would count as its own, and it waits for its own orders before it checks.</summary>
    [Fact]
    public void It_does_not_claim_the_orders_of_others() => Assert.Empty(new PayrollGuard(_default).ExternalOrderClaims);

    [Fact]
    public void Settings_on_the_edge_of_their_range_are_accepted()
    {
        _ = new PayrollGuard(_default with { Months = 1, WorstDrop = 1m, SafetyLine = 1m, FeeReserve = 0m });
        foreach (int hours in new[] { 1, 2, 3, 4, 6, 8, 12, 24 })
        {
            _ = new PayrollGuard(_default with { CheckEveryHours = hours });
        }
    }
}
