using System.IO.Compression;
using System.Text;
using TaxJar.Lab;
using Xunit;

namespace TaxJar.Tests;

public sealed class FetchTests
{
    [Theory]
    [InlineData("1735689600000")]
    [InlineData("1735689600000000")]
    public void Millisecond_and_microsecond_files_give_the_same_closing_time(string opened)
    {
        using MemoryStream file = new();
        using (ZipArchive zip = new(file, ZipArchiveMode.Create, leaveOpen: true))
        using (Stream entry = zip.CreateEntry("candles.csv").Open())
        {
            entry.Write(Encoding.UTF8.GetBytes($"{opened},1.0,2.0,0.5,1.5,10,ignored\n"));
        }

        // Opened 1 January 2025 00:00 UTC, so it closed four hours, or 14,400,000 ms, later. The prices are made up.
        Assert.Equal("1735704000000,1.0,2.0,0.5,1.5,10", Assert.Single(Fetch.Rows(file.ToArray())));
    }
}
