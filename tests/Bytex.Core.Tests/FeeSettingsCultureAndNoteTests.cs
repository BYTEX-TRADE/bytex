using System.Globalization;
using Bytex.Core.Model;

namespace Bytex.Core.Tests;

public sealed class FeeSettingsCultureAndNoteTests
{
    [Fact]
    public void Problems_formats_max_rate_invariantly_under_comma_decimal_culture()
    {
        CultureInfo prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = comma;

            FeeSettings settings = new() { Mode = FeeSettings.CustomMode, Maker = 0.2m, Taker = 0.001m };
            string problem = Assert.Single(settings.Problems());
            Assert.Contains("0.05", problem, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = prior;
        }
    }

    [Fact]
    public void Describe_preserves_note_in_venue_mode()
    {
        FeeSettings settings = new() { Mode = FeeSettings.VenueMode, Note = "VIP 2 tier" };
        Assert.Equal("venue rates (VIP 2 tier)", settings.Describe());
    }
}
