namespace ExitPilot.Tests;

/// <summary>Finds the files of this entry, wherever the tests run from.</summary>
internal static class Repository
{
    public static string Entry { get; } = FindEntry();

    public static string List(string name) => Path.Combine(Entry, "lists", name);

    private static string FindEntry()
    {
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "lists", "exits.csv")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("The lists of the entry were not found above the test folder.");
    }
}
