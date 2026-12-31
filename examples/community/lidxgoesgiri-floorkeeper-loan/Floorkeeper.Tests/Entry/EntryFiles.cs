namespace Floorkeeper.Tests.Entry;

/// <summary>
/// The committed run configs. In the Engine's repository the tests sit inside one entry; in our own they sit next to a
/// folder with all of them.
/// </summary>
internal static class EntryFiles
{
    /// <summary>The folder all paths below are relative to.</summary>
    public static string Root { get; } = FindRoot();

    /// <summary>The path of every run config.</summary>
    public static TheoryData<string> Paths() => [.. Find("backtest.json")];

    /// <summary>The path of every sheet with the terms that markets trade under.</summary>
    public static TheoryData<string> Sheets() => [.. Find("instruments.csv").Concat(Find("*-coins.csv"))];

    /// <summary>The path of the README of every entry.</summary>
    public static TheoryData<string> Readmes() => [.. Find("README.md")];

    /// <summary>The path of every summary; the table it was made from has the same name without <c>-summary</c>.</summary>
    public static TheoryData<string> Summaries() => [.. Find("*-summary.csv")];

    /// <summary>The text of every run config.</summary>
    public static IReadOnlyList<string> Configs() => [.. Find("backtest.json").Select(Read)];

    /// <summary>A report as the Engine wrote it.</summary>
    public static string AnyResult() => Read(Find("result.json").First());

    /// <summary>The README of an entry and every page next to it, one after the other.</summary>
    public static string Pages(string readme) =>
        string.Join("\n\n", Find("*.md").Where(page => Path.GetDirectoryName(page) == Path.GetDirectoryName(readme)).Select(Read));

    public static string Read(string path) => File.ReadAllText($"{Root}/{path}").ReplaceLineEndings("\n");

    private static IEnumerable<string> Find(string name) =>
        Directory.GetFiles(Root, name, SearchOption.AllDirectories).Select(path => Path.GetRelativePath(Root, path).Replace('\\', '/')).Order(StringComparer.Ordinal);

    private static string FindRoot()
    {
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            string entries = Path.Combine(folder.FullName, "entries");
            if (File.Exists(Path.Combine(folder.FullName, "instruments.csv")) || Directory.Exists(entries))
            {
                return Directory.Exists(entries) ? entries : folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("There is no entry above the tests.");
    }
}
