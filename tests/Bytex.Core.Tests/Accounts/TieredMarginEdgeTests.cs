using System.Globalization;
using Bytex.Core.Model.Accounts;

namespace Bytex.Core.Tests.Accounts;

public sealed class TieredMarginEdgeTests
{
    [Fact]
    public void TierFor_uses_magnitude_for_negative_short_notionals()
    {
        TieredMarginModel model = new(
        [
            new MarginTier(0m, 0.05m, 0.025m),
            new MarginTier(100_000m, 0.10m, 0.05m),
            new MarginTier(500_000m, 0.20m, 0.10m),
        ]);

        MarginTier longTier = model.TierFor(600_000m);
        MarginTier shortTier = model.TierFor(-600_000m);

        Assert.Equal(longTier, shortTier);
        Assert.Equal(0.20m, shortTier.InitialRate);
    }

    [Fact]
    public void First_tier_validation_error_uses_invariant_decimal_separator()
    {
        CultureInfo prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = comma;

            ArgumentException ex = Assert.Throws<ArgumentException>(() =>
                new TieredMarginModel([new MarginTier(0.5m, 0.05m, 0.025m)]));
            Assert.Contains("0.5", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = prior;
        }
    }
}
