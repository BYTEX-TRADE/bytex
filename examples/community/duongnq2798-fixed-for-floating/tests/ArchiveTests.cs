using System.IO.Compression;
using System.Security.Cryptography;
using FixedForFloating.Tool;

namespace FixedForFloating.Tests;

/// <summary>The prepare command on three invented files that are already downloaded, so nothing touches the network.</summary>
public sealed class ArchiveTests : IDisposable
{
    private const string OldFutures = "klines/BTCUSDT_210326/1h/BTCUSDT_210326-1h-2021-01.zip";

    private readonly string _root = Directory.CreateTempSubdirectory("fixed-for-floating-").FullName;

    public ArchiveTests()
    {
        const string Candle = ",100.0,101.0,99.0,100.5,5.0,0,0,0,0,0,0";
        Pin(OldFutures, $"open_time\n1609459200000{Candle}\n1609462800000{Candle}\n");
        Pin("klines/BTCUSDT/1h/BTCUSDT-1h-2021-02.zip", $"1612137600000{Candle}\n");
        Pin("fundingRate/BTCUSDT/BTCUSDT-fundingRate-2021-02.zip", "calc_time\n1612137600003,8,0.00010000\n");
    }

    private string Catalog => Path.Combine(_root, "catalog");

    private string DownloadedFiles => Path.Combine(_root, "archive");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task A_second_run_prints_the_same_counts_and_digest_and_rebuilds_nothing()
    {
        string[] first = await PrepareAsync();
        Assert.Equal("3 hourly bars and 1 funding rates", first[^2]);
        Assert.Matches("^Content digest [0-9a-f]{64}$", first[^1]);

        // Without the downloads a second build would fail, and a leftover file would not survive one.
        Directory.Delete(DownloadedFiles, recursive: true);
        string leftover = Path.Combine(Catalog, "leftover.txt");
        await File.WriteAllTextAsync(leftover, "");

        Assert.Equal(first[^2..], (await PrepareAsync())[^2..]);
        Assert.True(File.Exists(leftover));
        Assert.False(Directory.Exists(DownloadedFiles));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("3 hourly bars and 1 funding rates\nContent digest 94d7")]
    public async Task A_catalog_that_was_interrupted_is_built_again(string? marker)
    {
        string[] first = await PrepareAsync();
        string complete = Path.Combine(Catalog, "complete.txt");
        string leftover = Path.Combine(Catalog, "leftover.txt");
        await File.WriteAllTextAsync(leftover, "");
        File.Delete(complete);
        if (marker is not null)
        {
            await File.WriteAllTextAsync(complete, marker);
        }

        Assert.Equal(first[^2..], (await PrepareAsync())[^2..]);
        Assert.False(File.Exists(leftover));
        Assert.True(File.Exists(complete));
    }

    [Fact]
    public async Task A_catalog_without_the_holdout_is_not_mistaken_for_the_whole_one()
    {
        Assert.Equal("2 hourly bars and 0 funding rates", (await PrepareAsync(until: "2021-01"))[^2]);
        Assert.Equal("3 hourly bars and 1 funding rates", (await PrepareAsync())[^2]);
    }

    private async Task<string[]> PrepareAsync(string? until = null)
    {
        using StringWriter output = new();
        Assert.Equal(0, await Archive.PrepareAsync(Path.Combine(_root, "data.sha256"), DownloadedFiles, Catalog, until, output));
        return output.ToString().TrimEnd().ReplaceLineEndings("\n").Split('\n');
    }

    private void Pin(string path, string rows)
    {
        Directory.CreateDirectory(DownloadedFiles);
        string file = Path.Combine(DownloadedFiles, Path.GetFileName(path));
        using (ZipArchive zip = ZipFile.Open(file, ZipArchiveMode.Create))
        using (StreamWriter entry = new(zip.CreateEntry("rows.csv").Open()))
        {
            entry.Write(rows);
        }

        File.AppendAllText(Path.Combine(_root, "data.sha256"), $"{Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)))}  {path}\n");
    }
}
