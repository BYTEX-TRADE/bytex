namespace Floorkeeper.Tool.Verify;

/// <summary>
/// Compares a table with a committed one. Rows belong together by their first three columns: coin, month and setting.
/// Coins that were not run are no difference, so one coin can be checked without running the whole table.
/// </summary>
internal static class TableComparer
{
    private const int _keyColumns = 3;

    /// <summary>The first thing that differs, or null when nothing does.</summary>
    public static string? FirstDifference(string[] expected, string[] actual)
    {
        if (expected.Length < 2 || actual.Length < 2 || actual[0] != expected[0])
        {
            return "a table is empty, or the columns are not the same";
        }

        string[] columns = expected[0].Split(',');
        Dictionary<string, string[]> found = new(StringComparer.Ordinal);
        foreach (string[] row in actual.Skip(1).Select(line => line.Split(',')))
        {
            if (row.Length != columns.Length || !found.TryAdd(Key(row), row))
            {
                return $"{Key(row)} is there twice or is incomplete";
            }
        }

        HashSet<string> coins = [.. found.Values.Select(row => row[0])];
        foreach (string[] row in expected.Skip(1).Select(line => line.Split(',')).Where(row => coins.Contains(row[0])))
        {
            if (!found.Remove(Key(row), out string[]? other))
            {
                return $"{Key(row)} is missing";
            }

            for (int i = _keyColumns; i < columns.Length; i++)
            {
                if (!ResultComparer.AreSame(row[i], other[i]))
                {
                    return $"{Key(row)}: {columns[i]} expected '{row[i]}', got '{other[i]}'";
                }
            }
        }

        return found.Count == 0 ? null : $"{found.Keys.First()} is not expected";
    }

    private static string Key(string[] row) => string.Join(' ', row.Take(_keyColumns));
}
