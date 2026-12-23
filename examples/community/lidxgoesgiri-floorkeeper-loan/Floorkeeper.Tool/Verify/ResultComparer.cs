using System.Globalization;
using System.Text.Json;

namespace Floorkeeper.Tool.Verify;

/// <summary>
/// Compares what two runs did and earned. Times of the run itself, random ids and derived ratios are left out: they are
/// not part of the claim.
/// </summary>
internal static class ResultComparer
{
    private static readonly string[] _totals = ["backtestStart", "backtestEnd", "iterations", "totalOrders", "totalPositions", "faultedStrategies"];

    private static readonly (string Name, string[] Fields)[] _lists =
    [
        ("currencies", ["currency", "startingBalance", "endingBalance", "totalCommissions", "maxDrawdownPercent"]),
        ("orders", ["marketKey", "side", "type", "quantity", "filledQuantity", "status", "avgPx", "createdTime"]),
        ("fills", ["marketKey", "side", "lastQty", "lastPx", "commission", "eventTime"]),
        ("funding", ["timestamp", "marketKey", "rate", "quantity", "price", "currency", "amount"]),
        ("liquidations", ["timestamp", "marketKey", "quantity", "price", "currency", "equity", "maintenanceMargin"]),
        ("moduleCharges", ["timestamp", "module", "currency", "amount", "reason"]),
    ];

    /// <summary>The first thing that differs, or null when nothing does. A field that is gone or renamed differs.</summary>
    public static string? FirstDifference(JsonElement expected, JsonElement actual)
    {
        foreach (string name in _totals.Concat(_lists.Select(list => list.Name)))
        {
            if (!expected.TryGetProperty(name, out _) || !actual.TryGetProperty(name, out _))
            {
                return $"{name} is missing";
            }
        }

        return _totals.Select(name => FieldDifference("", name, expected, actual))
            .Concat(_lists.Select(list => ListDifference(list.Name, list.Fields, [.. expected.GetProperty(list.Name).EnumerateArray()], [.. actual.GetProperty(list.Name).EnumerateArray()])))
            .FirstOrDefault(difference => difference is not null);
    }

    /// <summary>Numbers are equal when their values are, however they are written.</summary>
    public static bool AreSame(string expected, string actual) =>
        expected == actual
        || (decimal.TryParse(expected, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal number)
            && decimal.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal other)
            && number == other);

    private static string? ListDifference(string name, string[] fields, JsonElement[] expected, JsonElement[] actual)
    {
        int shared = Math.Min(expected.Length, actual.Length);
        for (int i = 0; i < shared; i++)
        {
            foreach (string field in fields)
            {
                if (FieldDifference($"{name}[{i}].", field, expected[i], actual[i]) is { } difference)
                {
                    return difference;
                }
            }
        }

        return expected.Length == actual.Length
            ? null
            : $"{name}: expected {expected.Length}, got {actual.Length}; the first without a partner is {(expected.Length > shared ? expected : actual)[shared].GetRawText()}";
    }

    private static string? FieldDifference(string row, string field, JsonElement expected, JsonElement actual)
    {
        string wanted = Text(field, expected);
        string found = Text(field, actual);
        return AreSame(wanted, found) ? null : $"{row}{field}: expected {wanted}, got {found}";
    }

    private static string Text(string field, JsonElement row) => row.TryGetProperty(field, out JsonElement value) ? value.ToString() : "no such field";
}
