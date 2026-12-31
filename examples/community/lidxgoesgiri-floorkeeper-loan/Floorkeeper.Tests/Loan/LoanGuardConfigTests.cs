using Bytex.Core.Model.Data;
using Floorkeeper.Strategies.Loan;

namespace Floorkeeper.Tests.Loan;

public sealed class LoanGuardConfigTests
{
    private static readonly LoanGuardConfig _default = new()
    {
        SpotBars = CandleSeries.Parse(SyntheticMarket.SpotBars),
        PerpBars = CandleSeries.Parse(SyntheticMarket.PerpBars),
    };

    public static TheoryData<string, LoanGuardConfig> OutOfRange() => new()
    {
        { "openingLtv", _default with { OpeningLtv = -0.01m } },
        { "openingLtv", _default with { OpeningLtv = 0.51m } },
        { "worstDrop", _default with { WorstDrop = 0m } },
        { "worstDrop", _default with { WorstDrop = 1m } },
        { "safetyLine", _default with { SafetyLine = 0.99m } },
        { "checkEveryHours", _default with { CheckEveryHours = 0 } },
        { "checkEveryHours", _default with { CheckEveryHours = 5 } },
        { "checkEveryHours", _default with { CheckEveryHours = 48 } },
        { "addBand", _default with { AddBand = 0m } },
        { "trimBand", _default with { TrimBand = -0.01m } },
        { "maxFundingPerDay", _default with { MaxFundingPerDay = -0.001m } },
    };

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void A_setting_out_of_range_is_refused_by_name(string setting, LoanGuardConfig config)
    {
        ArgumentException error = Assert.Throws<ArgumentException>(() => new LoanGuard(config));

        Assert.Contains($"'{setting}'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>After a restart the Engine hands a position that only the venue remembers to the strategy that claims its market.</summary>
    [Fact]
    public void It_claims_the_coin_and_the_contract() =>
        Assert.Equal([_default.SpotBars.MarketKey, _default.PerpBars.MarketKey], new LoanGuard(_default).ExternalOrderClaims);

    [Fact]
    public void Settings_on_the_edge_of_their_range_are_accepted()
    {
        _ = new LoanGuard(_default with { OpeningLtv = 0.50m, SafetyLine = 1m });
        _ = new LoanGuard(_default with { OpeningLtv = 0m });
        _ = new LoanGuard(_default with { MaxFundingPerDay = 0m });
        foreach (int hours in new[] { 1, 2, 3, 4, 6, 8, 12, 24 })
        {
            _ = new LoanGuard(_default with { CheckEveryHours = hours });
        }
    }
}
