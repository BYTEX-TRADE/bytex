using System.Text;
using ListingFade.Tool;
using Xunit;

namespace ListingFade.Tests;

public sealed class UniverseTests
{
    private const string Header = "first_day,symbol,period,status,reason,established_1,established_2,established_3\n";

    private static readonly DateTimeOffset Before = Universe.Freeze.AddDays(-1);
    private static readonly DateTimeOffset After = Universe.Freeze.AddDays(1);

    /// <summary>
    /// A listing of 2024-09-10 and ten older contracts. A, B, C, D, E and F can stand in for it: B is exactly a year old,
    /// and D is excluded as a listing but not as a stand-in. The others are a day too young, lack a file for the month of
    /// the entry, or are barred.
    /// </summary>
    private static readonly ArchivedContract[] Archive =
    [
        Contract("NEWUSDT", "2024-09-10"),
        Contract("FUSDT", "2020-01-01", "2024-09"),
        Contract("EUSDT", "2020-01-01", "2024-09"),
        Contract("DUSDT", "2020-01-01", "2024-09"),
        Contract("CUSDT", "2020-01-01", "2024-09"),
        Contract("BUSDT", "2023-09-11", "2024-09"),
        Contract("AUSDT", "2020-01-01", "2024-09"),
        Contract("YOUNGUSDT", "2023-09-12", "2024-09"),
        Contract("SILENTUSDT", "2020-01-01", "2024-08"),
        Contract("UNFUNDEDUSDT", "2020-01-01", "2024-09") with { FundingMonths = [] },
        Contract("INDEXUSDT", "2020-01-01", "2024-09"),
    ];

    private static readonly Dictionary<string, Exclusion> Barred = new()
    {
        ["DUSDT"] = new("DUSDT", true, "rename"),
        ["INDEXUSDT"] = new("INDEXUSDT", false, "index"),
    };

    // Computed in Python: int(sha256(name).hexdigest(), 16) % 6 is 3, 4 and 0 for NEWUSDT, NEWUSDT#1 and NEWUSDT#2.
    private const string Expected = Header + "2023-09-11,BUSDT,development,included,,,,\n2023-09-12,YOUNGUSDT,development,included,,,,\n2024-09-10,NEWUSDT,holdout,included,,DUSDT,EUSDT,AUSDT\n";

    [Fact]
    public void The_shipped_file_follows_from_the_first_days_and_the_exclusions()
    {
        // The stand-ins need the whole archive, so this covers the other five columns; the universe command checks all eight.
        string[][] shipped = File.ReadLines("universe.csv").Skip(1).Select(line => line.Split(',')).ToArray();
        string rebuilt = Universe.Build(shipped.Reverse().Select(f => Contract(f[1], f[0])), Exclusion.Load("exclusions.csv"), DateTimeOffset.MaxValue);

        Assert.Equal(516, shipped.Length);
        Assert.Equal(shipped.Select(f => string.Join(',', f[..5])), rebuilt.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(line => string.Join(',', line.Split(',')[..5])));
    }

    [Fact]
    public void Stand_ins_are_a_year_old_trade_in_the_entry_month_and_are_not_barred() =>
        Assert.Equal(Expected, Universe.Build(Archive, Barred, DateTimeOffset.MaxValue));

    [Fact]
    public void Files_of_later_months_change_nothing()
    {
        IEnumerable<ArchivedContract> later = Archive
            .Select(c => c with { Days = [.. c.Days, new("2026-12-24", After)], CandleMonths = [.. c.CandleMonths, new("2026-12", After)], FundingMonths = [.. c.FundingMonths, new("2026-12", After)] })
            .Append(Contract("LATERUSDT", "2026-02-01", "2026-12"));

        Assert.Equal(Expected, Universe.Build(later, Barred, DateTimeOffset.MaxValue));
    }

    [Fact]
    public void A_file_of_the_period_added_after_the_freeze_is_left_out()
    {
        ArchivedContract[] backfilled = [.. Archive.Where(c => c.Symbol != "UNFUNDEDUSDT"), Contract("UNFUNDEDUSDT", "2020-01-01", "2024-09") with { FundingMonths = [new("2024-09", After)] }];

        Assert.NotEqual(Expected, Universe.Build(backfilled, Barred, DateTimeOffset.MaxValue));
        Assert.Equal((0, null), Compare(backfilled));
    }

    [Fact]
    public void A_file_of_the_period_rewritten_after_the_freeze_still_counts() =>
        Assert.Equal((0, null), Compare([.. Archive.Select(c => c with { Days = [c.Days[0] with { Written = After }] })]));

    [Fact]
    public void A_contract_missing_from_the_archive_is_a_failure_and_leaves_the_rebuilt_file()
    {
        (int exit, string? rebuilt) = Compare([.. Archive.Where(c => c.Symbol != "YOUNGUSDT")]);

        Assert.Equal(1, exit);
        Assert.Equal(Expected.Replace("2023-09-12,YOUNGUSDT,development,included,,,,\n", string.Empty, StringComparison.Ordinal), rebuilt);
    }

    [Fact]
    public void An_archive_page_gives_dates_directories_and_the_next_page()
    {
        ArchivePage page = Universe.ParsePage("""
            <?xml version="1.0" encoding="UTF-8"?>
            <ListBucketResult xmlns="http://s3.amazonaws.com/doc/2006-03-01/"><IsTruncated>true</IsTruncated>
            <Contents><Key>daily/AUSDT/4h/AUSDT-4h-2024-09-10.zip</Key><LastModified>2024-09-11T08:00:00.000Z</LastModified></Contents>
            <Contents><Key>daily/AUSDT/4h/AUSDT-4h-2024-09-10.zip.CHECKSUM</Key><LastModified>2024-09-11T08:00:00.000Z</LastModified></Contents>
            <CommonPrefixes><Prefix>daily/BUSDT/</Prefix></CommonPrefixes></ListBucketResult>
            """);

        Assert.Equal([new ArchiveFile("2024-09-10", new DateTimeOffset(2024, 9, 11, 8, 0, 0, TimeSpan.Zero))], Universe.Dated(page, "AUSDT-4h-"));
        Assert.Equal(["daily/BUSDT/"], page.Directories);
        Assert.Equal("daily/AUSDT/4h/AUSDT-4h-2024-09-10.zip.CHECKSUM", page.Next);
    }

    [Theory]
    [InlineData("<html><body>sign in</body></html>")]
    [InlineData("not xml")]
    public void An_answer_that_is_not_a_file_list_is_refused(string body) =>
        Assert.Throws<InvalidDataException>(() => Universe.ParsePage(body));

    private static ArchivedContract Contract(string symbol, string firstDay, params string[] months)
    {
        ArchiveFile[] files = months.Select(m => new ArchiveFile(m, Before)).ToArray();
        return new ArchivedContract(symbol, [new(firstDay, Before)], files, files);
    }

    private static (int Exit, string? Rebuilt) Compare(IReadOnlyList<ArchivedContract> archive)
    {
        string directory = Directory.CreateTempSubdirectory("listing-fade-").FullName;
        try
        {
            string path = Path.Combine(directory, "universe.csv");
            int exit = Universe.Compare(Encoding.UTF8.GetBytes(Expected), archive, Barred, path);
            return (exit, File.Exists(path) ? File.ReadAllText(path) : null);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
