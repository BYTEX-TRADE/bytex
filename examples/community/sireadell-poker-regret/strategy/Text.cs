using System.Globalization;

namespace Sireadell.PokerRegret;

/// <summary>Numbers to text and back without losing a digit, for the saved state and the ledger.</summary>
internal static class Text
{
    public static string Of(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    public static string Of(long value) => value.ToString(CultureInfo.InvariantCulture);

    public static string Of(IEnumerable<decimal> values) => string.Join(',', values.Select(Of));

    public static decimal Decimal(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    public static long Long(string text) => long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

    public static decimal[] Decimals(string text) => [.. text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Decimal)];
}
