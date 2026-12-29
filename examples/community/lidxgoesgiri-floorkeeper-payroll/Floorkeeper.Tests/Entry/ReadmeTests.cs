using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Floorkeeper.Tests.Entry;

/// <summary>Reads the pages of an entry the way somebody does who checks them: open the named file, look at the named field, compare.</summary>
public sealed partial class ReadmeTests
{
    [Theory]
    [MemberData(nameof(EntryFiles.Readmes), MemberType = typeof(EntryFiles))]
    public void Every_figure_to_check_is_in_the_file_it_names(string path)
    {
        string text = EntryFiles.Pages(path);
        List<decimal> amounts = [];
        foreach (string[] row in Tables(text).Where(table => table[0] is [_, _, "File", _]).SelectMany(table => table.Skip(1)))
        {
            string file = EntryFiles.Read(path.Replace("README.md", row[2], StringComparison.Ordinal));
            JsonElement field = row[2].EndsWith(".csv", StringComparison.Ordinal) ? Cell(file, row[3]) : Find(JsonElement.Parse(file), row[3]);
            if (field.ValueKind == JsonValueKind.Object)
            {
                DateTime created = DateTime.UnixEpoch.AddTicks(field.GetProperty("createdTime").GetInt64() / 100);
                Assert.Equal((row[0], created.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)), (row[0], row[1]));
            }
            else
            {
                decimal value = field.ValueKind switch
                {
                    JsonValueKind.Array => field.GetArrayLength(),
                    JsonValueKind.String => decimal.Parse(field.GetString()!.Split(' ')[0], CultureInfo.InvariantCulture), // Money: an amount and its currency.
                    _ => field.GetDecimal(),
                };
                amounts.Add(Math.Abs(value)); // A sentence says how much is short, without the sign.
                Assert.Equal((row[0], Number().Replace(row[1], shown => Like(shown.Value, value))), (row[0], row[1]));
            }
        }

        // The table of one treasury for every year has a test of its own.
        string others = string.Join('\n', text.Split('\n').Where(line => !line.StartsWith("| 1 October", StringComparison.Ordinal)));
        Assert.NotEmpty(amounts);
        Assert.All(Thousands().Matches(others), shown => Assert.Contains(amounts, value => Like(shown.Value, value) == shown.Value));
    }

    [Theory]
    [MemberData(nameof(EntryFiles.Readmes), MemberType = typeof(EntryFiles))]
    public void Every_group_is_a_row_of_the_summary(string path)
    {
        string text = EntryFiles.Pages(path);
        string[][][] tables = [.. Tables(text).Where(table => table[0][0] == "Group")];

        Assert.NotEmpty(tables);
        foreach ((string[] header, string[] row) in tables.SelectMany(table => table.Skip(1).Select(row => (table[0], row))))
        {
            // A row that names no file of its own is about the first summary the page names.
            string file = header[^1] == "File" ? row[^1] : SummaryFile().Match(text).Value;
            string[][] summary = [.. EntryFiles.Read(path.Replace("README.md", file, StringComparison.Ordinal)).Split('\n').Select(line => line.Split(','))];
            string[] Line(string setting) => summary.Single(line => line[0] == row[0] && line[1] == setting);
            int Column(string name) => Array.IndexOf(summary[0], name.ToLowerInvariant().Replace(' ', '_'));

            // A way to fail may be left out only when no run failed that way.
            foreach (string name in new[] { "Liquidated", "Below zero" }.Except(header))
            {
                Assert.Equal((row[0], name, "0 → 0"), (row[0], name, $"{Line("none")[Column(name)]} → {Line("guard")[Column(name)]}"));
            }

            foreach ((string name, string shown) in header.Zip(row).Skip(1).Where(cell => cell.First is not ("Setting" or "File")))
            {
                string expected = shown.Contains('→', StringComparison.Ordinal) ? $"{Line("none")[Column(name)]} → {Line("guard")[Column(name)]}" : Line("guard")[Column(name)];
                Assert.Equal((row[0], name, expected), (row[0], name, shown));
            }
        }
    }

    /// <summary>check.py takes every run it finds and has to know every table. The pages say how much that is.</summary>
    [Theory]
    [MemberData(nameof(EntryFiles.Readmes), MemberType = typeof(EntryFiles))]
    public void Pages_count_what_is_worked_out_a_second_time(string path)
    {
        string folder = Path.GetDirectoryName($"{EntryFiles.Root}/{path}")!, checker = File.ReadAllText($"{folder}/check.py");
        string[] tables = [.. Directory.GetFiles($"{folder}/tables", "*-summary.csv").Select(summary => summary.Replace("-summary.csv", ".csv", StringComparison.Ordinal))];

        Assert.Equal(6, Directory.GetFiles(folder, "result.json", SearchOption.AllDirectories).Length);
        Assert.Contains("This works out all six runs of this folder ", EntryFiles.Read(path), StringComparison.Ordinal);
        Assert.All(tables, table => Assert.Contains($"    '{Path.GetFileNameWithoutExtension(table)}': (", checker, StringComparison.Ordinal));
        Assert.Contains($"all {tables.Sum(table => File.ReadLines(table).Count() - 1)} rows of the {tables.Length} tables", EntryFiles.Pages(path), StringComparison.Ordinal);
    }

    /// <summary>The tables of a page: the header, then the rows, as cells without the marks around code.</summary>
    private static IEnumerable<string[][]> Tables(string text) =>
        from block in text.Split("\n\n")
        where block.StartsWith('|')
        let lines = block.Trim().Split('\n')
        select lines.Where((_, index) => index != 1).Select(line => line.Trim('|').Split('|').Select(cell => cell.Trim(' ', '`')).ToArray()).ToArray();

    /// <summary>A number of a table: <c>BTC 2025-10 none ending_balance</c> is in the row that starts with these cells, in the column of that name.</summary>
    private static JsonElement Cell(string table, string field)
    {
        string[][] rows = [.. table.Split('\n').Select(line => line.Split(','))];
        string[] steps = field.Split(' ');
        return JsonElement.Parse(rows.Single(row => row.Take(steps.Length - 1).SequenceEqual(steps[..^1]))[Array.IndexOf(rows[0], steps[^1])]);
    }

    private static JsonElement Find(JsonElement element, string field) =>
        field.Replace("]", "", StringComparison.Ordinal).Split('.', '[').Aggregate(
            element,
            (inner, step) => inner.ValueKind == JsonValueKind.Array ? inner[int.Parse(step, CultureInfo.InvariantCulture)] : inner.GetProperty(step));

    /// <summary>The value rounded to as many places as the shown number has.</summary>
    private static string Like(string shown, decimal value) =>
        value.ToString($"N{(shown.Contains('.', StringComparison.Ordinal) ? shown.Length - shown.IndexOf('.', StringComparison.Ordinal) - 1 : 0)}", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"-?[\d,]*\.?\d+")]
    private static partial Regex Number();

    [GeneratedRegex(@"\d{1,3}(,\d{3})+(\.\d+)?")]
    private static partial Regex Thousands();

    [GeneratedRegex(@"tables/[\w-]+-summary\.csv")]
    private static partial Regex SummaryFile();
}
