using System.Globalization;

namespace Bytex.Indicators.Tests.Support;

/// <summary>
/// Switches the current thread to a culture that writes 1234.5 as "1.234,5" and restores the previous one on dispose.
/// Named cultures cannot be created under InvariantGlobalization, so the culture is assembled by hand.
/// </summary>
internal sealed class CommaDecimalCulture : IDisposable
{
    private readonly CultureInfo _previousCulture = CultureInfo.CurrentCulture;
    private readonly CultureInfo _previousUiCulture = CultureInfo.CurrentUICulture;

    public CommaDecimalCulture()
    {
        CultureInfo culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NumberGroupSeparator = ".";
        culture.NumberFormat.CurrencyDecimalSeparator = ",";
        culture.NumberFormat.CurrencyGroupSeparator = ".";
        culture.NumberFormat.PercentDecimalSeparator = ",";
        culture.NumberFormat.NegativeSign = "~";
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;

        if (0.5m.ToString(CultureInfo.CurrentCulture) != "0,5")
        {
            Dispose();
            throw new InvalidOperationException(
                "CommaDecimalCulture did not take: the thread still writes numbers the invariant way.");
        }
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _previousCulture;
        CultureInfo.CurrentUICulture = _previousUiCulture;
    }
}
