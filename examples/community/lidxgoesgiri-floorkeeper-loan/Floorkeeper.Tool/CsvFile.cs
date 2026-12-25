namespace Floorkeeper.Tool;

/// <summary>Comma separated files with one known header line, no quoting, and LF line ends.</summary>
internal static class CsvFile
{
    public static IReadOnlyList<string[]> Read(string path, string header)
    {
        string[] lines = File.ReadAllLines(path);
        if (lines.Length == 0 || lines[0] != header)
        {
            throw new UsageException($"{path} must start with the line '{header}'.");
        }

        int columns = header.Split(',').Length;
        List<string[]> rows = [.. lines.Skip(1).Select(line => line.Split(','))];
        int wrong = rows.FindIndex(row => row.Length != columns);
        return wrong < 0 ? rows : throw new UsageException($"{path}: line {wrong + 2} must have {columns} columns.");
    }

    public static void Write(string path, string header, IEnumerable<string> rows)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, string.Concat(rows.Prepend(header).Select(row => row + "\n")));
    }
}
