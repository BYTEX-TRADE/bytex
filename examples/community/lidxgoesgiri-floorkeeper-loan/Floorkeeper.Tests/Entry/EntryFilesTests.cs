namespace Floorkeeper.Tests.Entry;

public sealed class EntryFilesTests
{
    /// <summary>Git on Windows writes these line endings into a checkout unless it is told not to.</summary>
    [Fact]
    public void A_file_with_windows_line_endings_reads_the_same()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "crlf.md");
        File.WriteAllText(file, "# Title\r\n\r\n| A |\r\n");

        Assert.Equal("# Title\n\n| A |\n", EntryFiles.Read(Path.GetRelativePath(EntryFiles.Root, file)));
    }
}
